# CanliSkor — Live Football Scores

[![CI](https://github.com/akerem12/canliskor/actions/workflows/ci.yml/badge.svg)](https://github.com/akerem12/canliskor/actions/workflows/ci.yml)

A Maçkolik-style web app for following live football scores in real time: Turkish Süper Lig, major European and South American leagues, the UEFA Nations League and international friendlies.
Portfolio project focused on backend design: background polling, caching, real-time push (SignalR), resilient external API integration and clean architecture.

> Status: **work in progress** (step 19: possible line-ups before kick-off).

## Architecture

```
backend/
  src/
    CanliSkor.Core/            Domain models, abstractions, polling + query logic, accounts (no infrastructure dependencies)
    CanliSkor.Infrastructure/  ESPN client (the only code that knows ESPN's JSON), other sources, push delivery, database
    CanliSkor.Api/             ASP.NET Core host (REST, SignalR, background polling)
  tests/
    CanliSkor.Core.Tests/             polling interval, poller and query logic
    CanliSkor.Infrastructure.Tests/   mapping tests against real, saved ESPN responses; migrations on a real PostgreSQL
    CanliSkor.Api.Tests/              in-memory integration tests of the HTTP contract
frontend/                      React + TypeScript (Vite): today's matches, live tab, goal highlights, match details
  src/api/                     REST client + types mirroring the API contracts
  src/live/                    SignalR hook, match detail hook + pure state reducer (unit-tested with Vitest)
  src/account/                 sign-in, registration, account and privacy pages, the account's data and transfers into it
```

Dependencies point inward: `Api → Infrastructure → Core`. ESPN's API is unofficial and undocumented, so it sits behind
`IFootballDataProvider`; replacing it means writing one new implementation.

### How data flows

```
ESPN ──► ScoreboardPollingWorker ──► IMatchStore (cache) ──► REST API ──────► clients (initial state)
         (BackgroundService)    │
                                └─► MatchChangeDetector ──► SignalR hub ──► clients (changes only)
```

Only the backend calls ESPN. Today and live data are served from the cache, so that traffic never adds load on the
external API.
After each fetch the new scoreboard is compared with the cached one; only matches whose score, status or clock
changed are pushed, and only to clients subscribed to that league.

**Smart polling.** Each league has its own rhythm; a round only fetches the leagues that are due:

| Situation in the league | Its next poll |
|---|---|
| A match is live / at half time (or past kickoff but not yet flagged live) | `LiveInterval` (5 s; asked past ESPN's 7-second cache) |
| Next kickoff is soon | 5 minutes before kickoff (`KickoffLeadTime`), then at `LiveInterval` |
| Nothing happening | `IdleInterval` (15 min) |
| A fetch failed | `LiveInterval` while a match is live, else at most `ErrorRetryInterval` (1 min); last good data keeps being served |
| ESPN turned us away (401, 403, 429) | `ErrorRetryInterval`, also while a match is live |

A few leagues are fetched side by side (`PollSchedule.MaxParallelFetches`), and one that is slow is not waited for: its
answer is taken in when it comes, while the next rounds go on without it. One league is never fetched twice at once.
ESPN counts days in New York, so a day in Istanbul is put together from two of ESPN's. `EspnDayCache` keeps those for
seconds while something is on and for minutes otherwise, so that yesterday isn't fetched again and again to follow a match of today.

**Is the list complete?** After a start the leagues come in one by one. `GET /api/matches` therefore says how much of the
day is there: `"completeness"` is `Loading` (not everything has been asked for yet), `Partial` (some leagues didn't
answer, `missingLeagues` names them) or `Complete`. The page shows a skeleton or a note instead of "no matches", and asks
again. When a league's list of a day changes (its first answer, a match added, moved or called off) the hub says
`MatchListChanged`, and pages showing that day load it again. What was already over or under way when the server first saw
it causes no notifications.

"Today" is the current date in Europe/Istanbul. Yesterday's scoreboard keeps being polled while it still has live
matches, so a game running past midnight updates until full time.

### Browsing other days

The poller only covers today (and yesterday while games run past midnight). Other days, at most a week away, are
loaded on first request by `OnDemandScoreboardLoader` and cached in the same store:

- a past day whose matches are all over is final and never fetched again;
- fixture lists are refetched at most every 30 minutes (kickoff times and postponements can change);
- at most 6 on-demand fetches run concurrently across the app (`OnDemandFetchGate`), with per-key coalescing so concurrent requests for the same resource share one ESPN call;
- if ESPN fails, the last cached copy is served.

The frontend keeps the selected day in the URL (`/?date=2026-10-10`), so links can be shared.

### Match details

A match has a page of its own: line-ups, events (goals with assists, penalties and own goals, cards,
substitutions), team statistics and both squads, as tabs.
They come from ESPN's match summary, loaded on request by `MatchDetailService` and cached in the store. How long
a cached detail is used depends on the match:

| Match | Refetched after |
|---|---|
| Live (or past kickoff) | `LiveInterval` (5 s): any number of viewers cost one ESPN call per interval |
| Scheduled | 30 minutes |
| Finished, postponed, cancelled | 6 hours (only late corrections can change) |

A cached detail is also stale as soon as the poller's scoreboard shows a different score or status for the match,
however young it is, so a pushed goal is followed by a detail that has the scorer. ESPN's summary can lag its
scoreboard; it is then asked once more with every poll. Detail fetches share the one-at-a-time gate with browsing. Only followed leagues and numeric ids are
accepted, and ESPN's summary is checked to belong to the requested league (ESPN serves any match under any league's URL).

An open match page is kept current by the server. The page subscribes to its match on the SignalR hub;
`MatchViewerRegistry` remembers which matches have viewers, and after each scoreboard poll `LiveDetailRefresher`
reloads the detail of every watched match that is in play and pushes it to that match's group. So cards,
substitutions and statistics arrive within one poll interval without the page asking, any number of viewers
cost one ESPN call per match per poll, and matches nobody is looking at cost none. A detail is some 40 KB, so one that
says the same as the last is only sent again after 30 s (`MatchViewerRegistry.RepeatAfter`); one that somebody else had
loaded, such as the notifications, is sent like any other. The page also reloads its detail
when a score or status change is pushed, which covers kickoff and full time. The open match and tab are kept in the
URL (`/?league=esp.1&match=401882858&tab=squads`); Back returns to the match list.

### Line-ups

The same summary carries both rosters, mapped by `EspnLineupMapper`. ESPN gives every starter a position (`CD-L`,
`DM`, `AM-R`, ...) and the team a formation (`4-2-3-1`), but not who stands where, so the rows are worked out:
starters are ordered from defence to attack, cut into rows of the formation's sizes, and each row is ordered left to
right. If the formation is missing or doesn't add up to the outfield players, players of the same depth form a row.
Substitutes are all listed as `SUB`, so one who came on takes the position group of the player they replaced.
Line-ups are `null` until both are announced, about an hour before kickoff.

The frontend draws both elevens on a vertical pitch, home team at the top, with shirt number, goals, cards
and the minute a player went off; the substitutes are listed below. If both teams' shirt colours are too alike, the
away team is drawn in white or black. Clicking a player shows their minutes and statistics. Minutes played aren't in the data, so `PlayingTime` works
them out from when a player came on, went off or was sent off and how far the match is.

### Attack Momentum

Which side is on top, minute by minute: the first card of a match's Overview, and once more at the top of the Statistics tab.
One bar per minute, the home side's up and the away side's down, in the teams' colours, with goals and red cards at their
minutes, the breaks set apart, extra time as far as it was played, and the present minute while the match is on. Pointing at
a bar, touching it or the arrow keys tell the minute, both values and what happened; the same is there as a list.

`AttackMomentum` works it out on the server (`Version` 1), so every page shows the same, and it comes with the match's
detail over the live connection. Every action counts in the minute it happened and fades over five; each half starts anew:

| Action | Points |
|---|---|
| Goal, instead of the shot it came from | 4 |
| Shot on target, or off the woodwork; a penalty is a shot like any other | 3 |
| Any other shot, blocked ones included | 1.5 |
| Corner | 1 |
| From inside the penalty area, where the place is known | +0.5 |
| More of the ball than the other side over the last five minutes | up to 1.5 |

Within a minute a side's best action counts in full and the others half: a shot, its rebound and the corner that comes of it
are one attack. The info button says so in the page's own words. Nobody measured whether it "is right"; it was tried on
recorded matches of 14 leagues, where it follows the story their events tell.

What it is drawn from (`MatchTimelines`), one or the other and never a mixture:

- **ESPN's commentary**, which has every shot and corner with its minute: every league but the Süper Lig. In matches before
  June 2026 some of its plays are missing, of the wrong type or the other team's; the sentences beside them are right and are what counts.
- **What our server saw.** For the Süper Lig ESPN writes no commentary, it only counts. `ObservedTimelines` watches these counts
  (and the share of the ball) on the scoreboard, which is polled every few seconds anyway, and times each one by when the
  count went up. That costs no request and needs no visitor. What happened while nobody was looking (a restart, a server
  that was asleep, more than 90 seconds between two looks) stays unknown and is hatched in the chart. Lost in a restart.
  A scoreboard that sends nothing but zeros may mean that nobody counts (the English fifth division does so all match
  long), so there is no chart before the first count or share of the ball; if that comes after the 15th minute, the time
  before it is unknown.

Goals come from the match's events in either case, so one that VAR takes back is gone from the chart as well; a count that
goes down and stays down takes its last action with it. **A match without such a timeline has no chart, and the page says
why.** Totals at the end tell nothing about when, so none is ever made out of them: a Süper Lig match our server didn't watch
stays without one. Dangerous attacks, entries to the box and big chances with their minute are in none of the sources.

Keeping the observed timelines for good would need a table (about 2 KB a match, under 1 MB for a Süper Lig season): not
done, as no match data is stored so far.

### Match analyses

The Statistics tab shows more than the figures, from what is on record and nothing else. `GET .../analysis` and
`.../comparison` are only asked for when somebody opens it, the first every 30 seconds while the match is in play.

| What | From | Where |
|---|---|---|
| Shot map | The place ESPN gives each shot (0 to 100 both ways; the lines are drawn where its figures have them) | Every league but the Süper Lig |
| Expected goals, adding up | ESPN's own value of each shot. Shots without one are left out and counted below the chart | Seen in the Premier League, La Liga, Argentina, Brazil, the Libertadores, the Sudamericana and the three European cups. Not in the matches looked at from Chile, Colombia, the Nations League and friendlies |
| Season comparison | The competition's results before the match: position, record, goals, clean sheets, home or away, last five. From three matches a team on | Every league with a table |

Everything in the charts is also there as a list. Penalty shoot-outs and own goals are in none of them.

**Expected goals** cost a request per shot (`EspnExpectedGoals`): each shot once, 200 requests a minute at most, three
shots as a sample as long as a match has shown no value, and all of them once more just after the match and three hours
after its kickoff, because ESPN goes over them. A visitor waits five seconds at most.

**The summary** on the Overview tab is put together from the events (`matchSummary.ts`), in both languages. Goals are only
told if they add up to the score, red cards if they are as many as the statistics say.

The calculations are in `matchAnalysis.ts` and `matchClock.ts`, the charts in `components/MatchCharts.tsx`: plain SVG in a
file of its own, fetched when the tab is opened. The momentum chart is `momentum.ts` and `components/Momentum.tsx`.

### Squads

The Squads tab lists both teams' registered players for the season, grouped by position, with shirt number,
nationality and age. They come from ESPN's team roster through `SquadService`, cached for 6 hours (a squad only
changes with a transfer), behind the same one-at-a-time gate and followed-leagues rule as match details. ESPN has no
usable data on coaches or on injured and suspended players, so the site doesn't show them.

### Leagues, tables and teams

The match list only shows leagues that have a match on the selected day, so a league disappears from it on days it
doesn't play (the South American leagues had no matches at all from 28 September to 1 October 2026). "Leagues &
teams" lists every followed competition at all times: its table, and from there every team.

A team page shows standing, stadium, the last five results with a W/D/L form guide, every match the team has
still to play, the table around it and the squad. Results and fixtures cover all the team's competitions (league,
cups, Europe), each labelled; matches of competitions the site doesn't follow are listed but can't be opened. Team names in a match's scoreline and in tables lead to
it; league names lead to the table. Results, fixtures and stadium come from ESPN's all-competitions team schedule (two calls, cached
15 minutes), tables from ESPN's standings API (cached 5 minutes), both through `LeagueInfoService` behind the same
one-at-a-time gate and followed-leagues rule as match details. The stadium is the venue of most of the team's home
matches; national teams have none. ESPN has no founding year for clubs, so the site doesn't show one.

The tables of home and away matches and of the last five, and the team's form, are added up from the season's results
(`TeamForms`); see [Player form and leaders](#player-form-and-leaders). They cost no request where the season is loaded already.

Every page has a link: `/?league=tur.1` (table), `/?league=tur.1&team=1895` (team), `/?view=leagues`. While data is
on its way pages show skeleton placeholders; a failed load shows what went wrong with a retry button.

### Live table

While a league's matches are on, its table can be seen as it would be if they ended now, with places gained and lost; the
official one is a press away. It is on the league's page, the match's and the team's; the small table at the side stays
official. `GET .../standings/live` calculates it when asked, from data that is there already.

The official table may take a result in at any moment and doesn't say so. So `LiveTable` never just adds to it: a row is first
explained by the season's results, and only where it is exactly their sum, with or without the match in question, is it
worked out anew. A result that is in already can't get in twice. If a row can't be explained, the match is named as not
counted. Point deductions stay, and before anything is shown the same rules have to give the official order for the
official points.

| Level on points | Leagues | Rule from |
|---|---|---|
| Goal difference, goals | Premier League, Champions, Europa and Conference League, Argentina, Chile, Colombia | [Premier League](https://www.premierleague.com/en/news/4183163), [UEFA, Article 18](https://documents.uefa.com/r/Regulations-of-the-UEFA-Champions-League-2026/27/Article-18-Equality-of-points-league-phase-Online), [LPF](https://www.ligaprofesional.ar/wp-content/uploads/2026/01/Reglamento-Torneos-LPF-Primera-2026.pdf) |
| Between the teams once they have played all their matches against each other, until then goal difference | Süper Lig, La Liga | [RFEF, Article 10](https://rfef.es/sites/default/files/2026-06/1._CNL_Primera_y_Segunda_Division.pdf); the Süper Lig's [regulations](https://www.tff.org/Resources/TFF/Documents/STATULER/2026-2027/2026-2027-sezonu-super-lig-musabakalari-statusu.pdf) don't say, the [press](https://www.goal.com/tr/haber/sueper-ligde-hangi-averaj-var-ikili-averaj-mi-genel-averaj/kngqblq6jcju1rndxvwibnsxd) does |
| Between the teams at once | Nations League, Libertadores, Sudamericana | [UEFA, Article 15](https://documents.uefa.com/r/Regulations-of-the-UEFA-Nations-League-2026/27/Article-15-Equality-of-points-league-phase-Online), [press](https://www.lance.com.br/libertadores/conmebol-faz-mudanca-de-regulamento-na-libertadores-e-sul-americana.html) for CONMEBOL |
| Wins, goal difference, goals | Brazil | [press](https://trivela.com.br/brasil/campeonato-brasileiro/brasileirao-criterios-desempate/) |

What comes after these (fair play, a play-off, drawing lots) isn't known here; such teams keep the official order. For Colombia
no rule was looked up: goal difference reproduces its table. In Chile the number of wins comes before the goals, by the
[press](https://www.alairelibre.cl/futbol/campeonato-nacional/liga-de-primera-criterios-desempate-sudamericana-descenso/); that isn't done here yet. Checked on
2026-12-28 with the recorded season of all 13 competitions: the last 1, 4, 9 and 18 matches taken out of the official table and
calculated in again gave the official table every time.

### Favourites

A star next to every team (in tables and on team pages) and every league (in the league list, on league pages and
above each league's matches) adds it to the favourites, or takes it out again. Without an account favourites live in the
browser's `localStorage` (`canliskor.favorites.v1`), so they survive a reload; while somebody is signed in they are the
[account's](#accounts). Either way a click shows at once everywhere on the page, and other open tabs follow.

The Favourites page collects the upcoming matches of all favourite teams (every competition they play in) and
favourite leagues (this month and next) into one list, soonest first, each match once: competition, date and time,
both teams with crests, the stadium, and links to the match and to both teams. All of it is one request
(`POST /api/matches/feed`), whatever the number of favourites; the server puts it together from what it has in memory. A bar of chips at the top, one per
favourite, narrows the list to that team or league. Without favourites the page explains how to pick some; if one
favourite fails to load, the others are still shown and the page says which one is missing, with a retry.

The page has a second tab for the players somebody follows, see [Following players](#following-players), and a third
with the [notifications this device got](#past-notifications).

#### The personal part of the day's list

Above the leagues of a day stand, in this order and only if there are any (`personalMatches` in `pinned.ts`):

1. **Pinned matches**, whoever plays. "Pin" on a match's page keeps it there until a day after kick-off. Pins are only on
   this device (`canliskor.pinned.v1`, 50 at most), and only show on the match's own day.
2. **My teams:** the matches of favourite teams.
3. **My players:** the matches of the clubs of players somebody follows, with their names. The clubs come with
   `POST /api/players`, asked for once the scores are there. It is the club's match, not a promise that they play, and
   a national team's match isn't recognised.

A match is there once, in the first of the three it belongs to, and always in its league as well. Favourite leagues come
before the others.

The code is in `frontend/src/favorites`: `favorites.ts` (data and pure operations), `FavoritesProvider.tsx` and
`useFavorites.ts` (state and storage), `FavoriteButton.tsx` (the star), `feed.ts` (merging and filtering matches)
and `FavoritesPage.tsx`.

### Following players

The star in a player's profile (which opens wherever a player's name is) follows them, up to 100. The tab "Players" on the
Favourites page lists them with their present club, a bell that mutes one without forgetting what was chosen, and what to
hear about each:

| Kind | Sent when |
|---|---|
| `start`, `bench` | The line-ups are out, all of a match's players in one notification |
| `on`, `off` | A substitution |
| `goal` | A goal, penalties included. An own goal isn't one |
| `assist` | With the goal if it is known by then, else as soon as it is |
| `card` | Yellow or red. A card that is gone from the data for two minutes counts as taken back, which is said too |
| `rating`, `best` | The [ratings](#player-ratings) are final, about an hour after the match. While ratings are off the page says so and these two can't be chosen |

- **Who it is about** goes by ESPN's id for the person, which stays the same after a transfer, and by who is in a match's
  line-ups (before those are out: in the two squads). So it doesn't matter for which club or national team they play, as
  long as the site follows the competition. Name and club shown on the page come from ESPN (`POST /api/players`), at
  most a day old; until they are there, the page shows what was known when the player was starred.
- **One thing that happened is one notification** for each subscriber, however many reasons they have for it: a goal of a
  followed player for a followed team is the team's notification, with the scorer in it. If ESPN corrects the scorer later,
  whoever follows one of the two hears of it once. A goal that is ruled out is said like any other.
- **Goals never wait** for an assist, a rating or anything about players: they go by the score, like a team's. Matches
  followed only for their players are looked at when the score or state changes and otherwise every 30 seconds.
- **Muting:** the bell on a match silences its players as well; the bell on a player silences that player in every match.
- **After a restart** what happened before counts as known: it isn't sent again, and what happened meanwhile isn't made up
  for. A rating goes out only if it can't have been final before the restart.
- A browser that can notify only from an open page (no push) gets nothing about players, and the tab says so.

A guest's players are in the browser with the other favourites, and with the push subscription on the server, so that it can
send anything. An account's are in the table `user_favorite_players` and hold for all of its devices.

The code: `FollowerIndex` (who follows whom, the other way round), `MatchNotifier.Players.cs`, `PlayerRatingNotifier` and
`MatchNotificationText.Players.cs` in `CanliSkor.Core/Notifications`; `followedPlayers.ts`, `PlayersTab.tsx`,
`PlayerAlertSettings.tsx` and `usePlayerDetails.ts` in `frontend/src/favorites`.

### Hidden scores

"Hide scores" in the settings is for whoever watches a match later (`frontend/src/spoilers.ts`). On this device the scores
of the last seven days, of matches in play as well, are then a question mark: in the lists, on team pages, in the
favourites, in earlier meetings, in a player's form and in the page's title. A match's page shows neither events nor
line-ups nor statistics until "Show score" is pressed, which holds for that match until the page is closed. The server
writes this device's notifications without a score or scorer; every goal, assist, penalty and red card reads "Something
happened in the match" with one and the same tag, so nobody can count along, not even for a followed player. Line-ups,
substitutions, yellow cards, half time and full time are still told, without the score.

Not covered: tables, team totals and leaders, which can give a result away (the switch says so), and Formula 1.

### Match alerts

Browser notifications for goals, kick-off, half time, the second half and full time (and a goal ruled out, a match
postponed or cancelled). Two ways to get them:

- **Favourite teams:** one switch on the Favourites page turns alerts on for every match of every favourite team.
  Favourite leagues never alert, as that would be every goal of a league.
- **A single match:** the bell on a match's page ("Notify me") turns alerts on for that match only, whoever plays.
  It is forgotten a day after kickoff.

Alerts are made in the browser from the `MatchUpdated` messages the page already receives over SignalR
(`frontend/src/alerts`: `alerts.ts` decides what is news and words it, `useAlerts.ts` holds the settings in
`localStorage` and shows the notification, `AlertControls.tsx` has the switch and the bell). So they need the
browser's permission, which is asked for on first use, and they work while the site is open in a tab, also in the
background, but not once the tab or the browser is closed. Clicking a notification opens the match.

#### Notifications with the site closed: kick-off reminder and line-ups

Two notifications are sent by the server as Web Push, so they arrive with the site (and on phones the browser)
closed, for the same matches: favourite teams while the switch is on, and matches with a bell.

- **30 minutes before kick-off:** "Match Reminder: Home vs Away". If the kick-off is moved, the reminder moves
  with it; a match postponed or cancelled gets none.
- **Line-ups announced:** "Lineups Confirmed: Home vs Away", once per match, as soon as ESPN's match summary has
  both starting elevens. It opens the match on the Line-ups tab.

Each has a checkbox under the alerts switch on the Favourites page; both are on by default. The text follows the
site's language (team names stay in ESPN's spelling).

How it works:

- **Browser:** `frontend/public/sw.js` is a service worker that only shows pushed notifications and opens the
  match on a tap; it caches nothing. `frontend/src/alerts/push.ts` subscribes the browser (`PushManager`) and
  tells the server what it follows (subscription, favourite team ids, watched match ids, the two checkboxes, the
  language): the first time with `POST /api/push/subscriptions`, which answers with an id and a secret, from then on
  with `PUT /api/push/subscriptions/{id}`. It repeats this on every visit, every change, and every 10 minutes while a
  tab is open.
- **Ownership:** only the id together with the secret (header `X-Push-Secret`) changes or ends a subscription; knowing
  somebody's push address is worth nothing. The server keeps the secret's hash only. A browser that lost its secret, or
  subscribed before there were secrets, gets a new one with `POST`: its push address and the address's two keys,
  which never leave the browser otherwise, prove that it is the same browser.
- **Server:** `MatchNotificationWorker` runs `MatchNotifier` every 15 seconds and wakes immediately whenever a scoreboard poll detects a change or somebody follows something new (`NotificationSignal`). While the scoreboard has a goal that the match's events don't have yet, it looks again every 5 seconds, for a minute at most. It reads the scoreboards the poller already holds, delivers reminders, line-ups, and live match events (kick-off, goals, disallowed goals, penalties, red cards, half-time, second half, full-time) with bounded parallel push delivery, and remembers what was sent in `NotificationLog`. `WebPushSender` (`Lib.Net.Http.WebPush`) encrypts and delivers to browser vendor push services only.
- **Keys:** the server's key pair (VAPID) is derived from the setting `Push:Secret` (`Push__Secret` on Render,
  generated by `render.yaml`). Without a secret a random pair is made at startup, which is fine locally.
- **Storage:** subscribers are kept in a Postgres database (see [Database](#database-and-migrations)), their addresses
  encrypted once there is an `Encryption__Key`, so a restart or a deploy loses nobody. The server reads it once at startup
  (`PushSubscriberStorageWorker`) and writes only when a subscriber really changes (`PushSubscriberRegistry`), so
  the database sleeps most of the time. If it can't be reached, notifications carry on from memory and the server keeps
  trying to write; it never claims something is stored that isn't: such an answer is `202` with `"storage": "pending"`.
  Without a database (a plain `dotnet run`, the tests) the answer says `"memory"`, and subscribers come back when each
  browser next opens the site.

Limits to know about:

- Nothing promises that a notification arrives: it takes the data source, this server, the push service and the device.
- What was already sent is remembered **in memory** only. A restart between a notification and its kick-off sends
  it once more; on the device it replaces the first one (same tag) instead of adding a second.
- iPhone and iPad only allow notifications for a site added to the Home Screen and opened from there.

#### Quiet hours

A device can have hours without notifications, chosen in the settings: whole hours in Istanbul time, across midnight if
need be (`canliskor.quietHours.v1`). The server doesn't send that device anything then and doesn't make up for it
afterwards; what happened counts as told. They belong to the device, so a phone can be quiet while a computer isn't,
also with the same account. `PUT /api/push/subscriptions/{id}` carries them as `quietHours: { from, to }`, and an open page that
shows its own notifications goes by them, too. Code: `QuietHours.cs`, `frontend/src/alerts/quietHours.ts`.

#### Past notifications

The tab "Notifications" on the Favourites page lists what this device was shown in the last seven days, 50 at most. The
list never leaves the device: `sw.js` writes what it shows into the browser's IndexedDB (`canliskor`, store
`notifications`), and `frontend/src/alerts/history.ts` reads it; a correction takes the place of what it corrects. Signing out clears it.
The Android app only knows of those that came while it was open, were tapped, or still stood among the phone's
notifications when it was opened; the tab says so.

#### Notifications in the Android app

The Android app (the site in a Capacitor shell, `frontend/android`) has neither the browser's Notification API
nor a service worker, so the same notifications take another road there:

- **From the server:** the reminder and the line-ups go through Firebase Cloud Messaging. The app asks Android
  for permission, gets a registration token from Firebase and sends it with `POST /api/push/subscriptions`
  (`token` in place of the browser's subscription). A token proves nothing by itself, so the server answers `verify`
  and sends the id and the secret to that phone as a silent message; the app then confirms with `PUT`, and only then is
  it stored like any subscriber, marked as channel `Fcm`. An app from before this change can no longer register: it has
  to be built anew (phones already registered keep getting their notifications). `ChannelPushSender` then sends each notification the way its subscriber is reached: `WebPushSender` for
  browsers, `FcmPushSender` for the app. Android shows the notification by itself while the app is closed.
- **From the open app:** goals, kick-off, half time and full time are shown with the phone's own notifications
  (`frontend/src/native/notifications.ts`). The app's live connection rests in the background, so these only
  arrive while the app is open.
- **A tap** opens the match (the line-ups tab for the line-ups notification), also when it has to start the app.

Two files tie the app to the Firebase project, and neither is in the repository:

- `frontend/android/app/google-services.json` (Firebase console: Project settings, Your apps): the app's side.
  Without it the app builds but can't register for notifications.
- The project's service-account key (Project settings, Service accounts, Generate new private key): the
  server's side, as the setting `Firebase:ServiceAccount` holding the whole file's text (`Firebase__ServiceAccount`
  on Render). Without it the server sends nothing to the app; browsers are not affected.

### Accounts

An account is optional and free: scores, favourites and notifications work without one, exactly as before. It takes an
e-mail address and a password, nothing else. While somebody is signed in, favourites, the bells on matches, language,
theme and the odds setting are the account's, on every device; what a guest had on the device stays there, apart.

| Step | What happens |
|---|---|
| Register | The answer is the same whether or not the address has an account; whoever has one gets a mail saying so |
| Confirm | The mailed link (24 hours, works once) opens a page that asks for the password again, so somebody else's typo can't open an account in your name. Without it nobody can sign in |
| Sign in | A new session each time. Without "keep me signed in" it ends after 24 hours without a visit and 7 days at most, otherwise after 30 days |
| Forgotten password | The link lasts 15 minutes and works once. A new password signs out everywhere |
| Change password | Asks for the old one; every other device is signed out, this one gets a new session |
| Sign out | Ends the session on the server too, and this device's notifications for the account; the page goes back to being a guest's. What the account holds stays |
| Delete | Asks for the password, then deletes the account and everything that belongs to it at once |

How it works:

- **Sessions** are random values; the database keeps their SHA-256 only. The website has it in the cookie
  `__Host-canliskor-session` (`HttpOnly`, `Secure`, `SameSite=Lax`), which scripts can't read. The Android app can't use
  such a cookie, so it gets the value in the answer, keeps it in the Android key store
  (`@aparajita/capacitor-secure-storage`) and sends it as `Authorization: Bearer`. Which of the two it is depends on the
  request's `Origin`; the website never gets to see the value. The app's data isn't part of phone backups.
- **Passwords** are hashed with Argon2id (19 MiB, 2 passes), one at a time and with at most 10 waiting, so many sign-ins
  at once can't use up the free server's memory: the next one is told to try again. A stored hash with weaker settings
  is renewed at the next sign-in.
- **Mails** go out over the https API of Brevo or Resend, as Render's free plan blocks SMTP. Without a provider nobody can
  register or reset a password, and the page says so; signing in works. While developing, a mail is written to the
  console instead, links included. In production a link is never logged.
- **Without a database or an `Encryption__Key`** there are no accounts and the button is gone; the log says which is missing.
  The key is needed because only the encrypted table can record whose device a notification address is on. **While the
  database is down** the scores go on, and account pages say that they can't be reached; nobody is taken for signed out
  because of it.

The code: `CanliSkor.Core/Accounts` (rules), `CanliSkor.Infrastructure/Accounts` and `/Email` (database, hashing, mails),
`CanliSkor.Api/Security` and `/Endpoints` (sessions, limits, answers), `frontend/src/account` (pages).
Google sign-in and the like would be a further way into `AccountService`, next to `SignInAsync`; sessions don't depend on
the password.

#### Where a signed-in visitor's data is

- **The database is the lasting copy**, the page holds it in memory (`accountStore.ts`). A click shows at once and is sent
  one after another; one that fails is undone and the page says why. Nothing of it is written to `localStorage`, except
  `canliskor.account.v1`: the account's language and theme, so that a reload starts in the right look. It holds no address
  or id and is gone with signing out. Until the server has said who is there, neither a guest's nor an account's
  favourites are shown on a device that has this note.
- **Several devices:** favourites and bells are set one by one ("this team: on"), so two devices don't undo each other.
  Preferences carry a version; a change based on an old one is refused (`409`), and the page chooses again on top of the
  new ones. A page tells the server which live connection it has (`POST /api/me/live`). When the account changes, the
  others get `AccountChanged`, which says nothing but that, and load again. The hub itself stays anonymous, and nobody
  polls; coming back to a page after a minute also loads again.
- **Notifications** belong to the account while somebody is signed in: `PUT /api/me/push/{id}` takes the session **and** the
  subscription's secret, so neither an address nor a session alone can claim a device. From then on the account's tables say
  what the device hears about. Signing out, removing a device, a new password and deleting the account end them on the
  server at once; the subscription never passes to a guest or to another account. A session that merely runs out
  leaves them on until somebody opens the site there again.

#### Carrying over what is on a device

After signing in, a card asks whether the teams, leagues, players and matches a guest saved on this device shall go into the account;
nothing is carried over by itself, as a device may be shared. "Later" asks at the next visit, "no" only when there is
something new; the account page keeps offering it.

- What the account has stays, only what is missing is added; a player keeps what the account chose; a muted match wins over a picked one; preferences fill gaps
  only (the "dark" and "off" that older versions stored by themselves don't count as chosen).
- Damaged entries cost none of the others. What the account can't take (no room, a league the site no longer has) is
  named and stays on the device.
- The transfer gets an id and is written down (`canliskor.import.v1`) before it is sent. If the answer is lost, the very same
  is sent again, also from another tab or after a reload; the server does it once, in one transaction, and gives the same
  answer. The same id with other content is refused.
- Only then are the entries that arrived taken off the device, and only if they weren't changed meanwhile.
- Push addresses, tokens and the device's id are no part of it.

#### Setting accounts up on Render

1. **A mail service.** Open a free account at [Brevo](https://www.brevo.com) (a confirmed sender address is enough) or
   [Resend](https://resend.com) (needs a domain of one's own) and make an API key. Free plans have a daily limit and can
   change; `Accounts__MailsPerDay` (80) stays below it.
2. **Back up the database** ([how](#backup-and-recovery)).
3. **Settings** in Render under Environment: `Encryption__Key` (keep a copy somewhere safe!), `Email__Provider`,
   `Email__ApiKey`, `Email__From`, `Accounts__ContactEmail`, and `Database__MigrateOnStart=true` for the new tables.
4. Deploy, then register with an address of your own and see whether the mail arrives, also in the spam folder.

### Match odds

Matches that haven't kicked off show the bookmaker's 1X2 prices (home win, draw, away win) as decimal odds on the
match list, on the Favourites feed and on the match page, with the favourite marked in gold. ESPN carries one
bookmaker's lines for every followed league, on the scoreboard (`odds`) and in the match summary (`pickcenter`),
so there is no second data source and no API key. ESPN quotes American odds; `EspnOddsMapper` converts them
(-450 → 1.22, +950 → 10.50). A match without posted odds simply shows none. The odds are information, not advice.

### Player profiles

Any player's name (in the squads, the line-up sheet, the match events) opens a profile dialog: name, number,
position, nationality with flag, age, height, club, and this season's numbers: a Total tab first (everything
added up, club and country), then one tab per competition
(league, cups, internationals). `GET /api/leagues/{code}/players/{id}` answers from ESPN's athlete page and its
overview, cached for 30 minutes. What isn't there is left out rather than made up: substitute appearances are only
known for the player's main league. Minutes and passes come from another part of ESPN, see
[Player form and leaders](#player-form-and-leaders). ESPN has a portrait for very few footballers, so photos come from other sites, as do coaches and market values.
These and the detailed player statistics are loaded beside the match, never with it: scores and notifications don't wait
for them, and Transfermarkt is left alone for a while when it keeps failing.

### Player form and leaders

What players and teams have been doing, from ESPN alone: no rating, no other source, nothing stored for good.

| What | Where | How |
|---|---|---|
| Form | Tab in the player's window | Season, last ten and last five matches of one competition side by side, per 90 minutes, per match or in all; below them the ten matches |
| Comparison | Tab in the player's window | Another player of the same competition and season, chosen by team. Goalkeepers only with goalkeepers |
| Leaders | A league's Leaders tab | Goals and assists per 90 minutes, shots, shots on target, accurate passes, saves, yellow cards, fouls: the first ten each |
| Tables | A league's and a team's table | The same table at home, away, and of everybody's last five matches |
| Team form | A team's page | Season, home, away, last ten and last five with points per match, clean sheets, matches without a goal |

**Enough to go by.** A number per 90 minutes needs 450 minutes in a season, 300 in the last ten matches and 180 in the last
five; one per match needs three matches. With less there is a dash and a line that says why. The leaders per 90 minutes need a
third of the season's minutes so far and never less than 450.

**Counted or not.** For the Süper Lig, Argentina and part of Colombia, ESPN has a zero for key passes, interceptions,
recoveries and duels where nobody counted. `EspnPlayerNumbersMapper` tells these from real zeros (whoever is counted has at
least as many touches as passes) and makes them `null`; the page leaves them out. A comparison only has what is known of both.

**Leaders per 90 minutes.** ESPN orders players by how many goals they have, not by how many in 90 minutes, and each one's
minutes cost a request. `RateLeaders` goes down the list until nobody further down could still be among the best, so the
list is right and not just the best of those looked at. If the list ends before that is certain, it is shorter than ten.

**ESPN's traps**, all seen in real answers: a season has several entries for a player, one per club and stage, and its
"total" is the latest club's only, so they are added up; a match between the present and the former club is listed for both, so
the matches around it decide; a player who moved is in the leaders twice with the same numbers, so whoever's appearances don't
fit is left out.

**Cost.** A player's form takes about 14 requests the first time, a league's boards per 90 minutes about 65 and the others
about 22 each, 400 a minute at most (`EspnPlayerNumbers`), only when somebody opens them. Form is kept for 30 minutes, the
boards for 3 hours, the numbers of a match that is six hours old for 2 days. All of it is in memory only: after a restart it is
fetched again.

**Not here, and why.** A team of the week and players of the day need every match
of a round rated and kept: ratings are in memory for two days and can't be fetched again for free, so it
would take a permanent table (an estimated 9,500 rows for a Süper Lig season) and a decision against today's rule of storing
no match data. ESPN's lists of injuries, suspensions and transfers are empty for footballers. Nothing the site has access to
gives the place of every touch, so there is no heat map.

### Player ratings

A match's line-ups show a rating from 1 to 10 for each player, in seven colours: under the name on the pitch, on the bench for
whoever came on, and in the player's sheet with where it comes from, how old it is, whether it may still change, how it moved
during the match and the player's figures. The man of the match has a card in the Overview. There are two sources:

| Source | Switch | What it covers |
|---|---|---|
| [API-Football](https://www.api-football.com) | `API_FOOTBALL_KEY` (and `ApiFootball__Enabled`, which is on) | the leagues in `ApiFootball:Leagues` (the Süper Lig) |
| CanlıSkor Rating, our own | `PlayerRatings__Own`, which is on | matches whose passes and tackles ESPN counts for each player: seen in the Süper Lig, England, Spain, Germany, Italy, France, Argentina and the European and South American cups |

A match has one source at a time and never a mixture (`PlayerRatings`):

1. API-Football's ratings, if they cover at least half of those who have played 15 minutes and, while the match is on, are
   less than 30 minutes old.
2. Our own, if anybody's figures are enough. Where ESPN has none for a player, API-Football's figures do.
3. Neither: no numbers, and the page says why (`noRatings`: `TooEarly` in the first 15 minutes, `Loading`, or `NoStatistics`).
   Our own cost a request a player, 400 a minute for all visitors together. A match for whose players the minute has no room
   isn't begun but tried again ten seconds later, and the page says `Loading` meanwhile: of 23 finished matches opened in the
   same moment, 12 had their ratings within 6 seconds and the others when the minute was over.
   A player's sheet then still shows what goals and cards would count.

Nobody who didn't play, or who can't be told for certain, has a rating, and a missing or zero one is never shown. Nothing else
depends on ratings: scores, events and their notifications come from ESPN alone and never wait for one. Only the two kinds of
notification about ratings need them, see [Following players](#following-players); a match somebody only waits for the end
of costs API-Football's two final looks.

New ratings reach whoever has the match open over the live connection, also while the score stays the same and for four
hours after kickoff, as long as figures are still being corrected. API-Football's carry a time of their own, by which the page keeps the newer ones if an older answer arrives late. The
history is what this server saw: it starts when somebody first opens the match, has a point at most every three minutes, and
is lost in a restart. Once a match is over, `BestPlayer` names the man of the match, but only if at least 80 % of each
team's players with 45 minutes or more have a rating. Goals and then assists decide between equals; if they don't, nobody is named.

#### API-Football

The provider sells access to its data, not a licence to publish it: as we read its terms, whoever runs the site has to have the
rights that are needed, and those come from their holders (leagues, clubs), not from the provider. Giving the site
a key is therefore the decision and the responsibility of whoever runs it. The code is in `Infrastructure/ApiFootball`; without
a key, or with `ApiFootball__Enabled=false`, none of it is even registered. It is off while developing.

How a rating comes about is the provider's own business, and the page says no more than that. Where ESPN has only the basic
statistics, the detailed ones (passes, tackles, duels) are shown as well, named as API-Football's.

The free plan allows 100 requests a day and 10 a minute, and one request brings one match. So:

- `MatchRatingsWorker` asks, never a visitor's request. It only asks about matches whose page somebody has open
  (`MatchViewerRegistry`), once for everybody, one request at a time. One list a day (`fixtures?date=`) tells the numbers of all
  its matches.
- A match is looked at every 5 minutes from the 10th minute on, once during the break, and 10 and 60 minutes after the end:
  about 24 requests. If the day's requests wouldn't last to the end of the open matches and of those still to come today, the
  rhythm slows down.
- A match of today or yesterday that is over when somebody opens it is looked up once, if today's matches leave a request for it.
  Older ones the free plan refuses.
- `ApiFootballQuota` decides about every request. After a start and at midnight UTC it asks the provider how many are used, so
  a restart never counts from zero. 20 a day are never used, and the last two looks at each match are kept aside from the beginning. It
  obeys `Retry-After`, and rests for an hour when the key or the account is refused. With nothing left, the last ratings stay.
- Matches are told by league, season, both teams' ids and the kickoff (`FixtureMatcher`); players by team, place in the line-up,
  shirt number and name together (`PlayerMatcher`). In doubt there is no rating.
- Ratings are in memory only, never in the database. A restart loses them; those of a match in play come back with the next look.

A day's requests, measured with a made-up provider: all matches at the same time, a hundred visitors at each who keep reloading
(`The_days_requests_last_to_the_end_of_all_matches_and_some_are_never_used`):

| Matches at once | Requests | Oldest rating in the second half |
|---|---|---|
| 1 | 24 | 5 minutes |
| 3 | 70 | 5 minutes |
| 5 | 76 | 11 minutes |
| 10 | 77 | 22 minutes |

More than 80 a day are never sent, whatever happens. A hundred visitors cost what one does.

#### CanlıSkor Rating, version 2 (experimental)

`CanliSkorRating` calculates from the statistics the page has anyway, so it costs no request. Everybody starts at 6.0;
added and taken off are goals and assists, shots and chances, passing, defending and duels, saves, goals conceded, and cards,
fouls and offsides, weighted by position. The sheet lists what each part counted.

- What there is much of counts less and less: the tenth tackle isn't worth what the first was.
- Nothing counts twice: a goal isn't a shot on target as well, an assist no key pass. A goal from the spot counts half.
- It is calculated anew from the current totals every time, never added up, so a goal the VAR takes back is simply gone.
- A missing figure is not a zero. Without passes and tackles, a position and 15 minutes there is no rating. A figure that
  somebody in the match has is a zero for whoever lacks it; one that nobody has wasn't counted. For the Süper Lig ESPN counts no
  interceptions, blocks, recoveries, duels, key passes or dribbles, so its defending is measured by tackles and clearances alone.
- Mistakes leading to goals aren't in ESPN's data; own goals and penalties given away or missed are, and count.

The weights were set by hand and then compared with API-Football's ratings of the same players in three matches, two of the
Süper Lig's and one of the Premier League's (December 2026; 100 ratings, from the same figures):

| | Version 1 | Version 2 |
|---|---|---|
| Mean, theirs 6.87 | 6.14 | 6.72 |
| Mean distance | 0.73 | 0.36 |
| Correlation | | 0.78 |

With ESPN's figures the leagues come out alike: means from 6.7 (Süper Lig) to 7.1 (France) over 539 ratings, eight in ten between
6.1 and 7.7. That is a check of the balance against somebody else's opinion in three matches, not proof. Hence "experimental",
on the page too. Change a weight, and `Version` has to change with it (`CanliSkorRatingTests.Version_2_is_what_it_was`
reminds of it).

### Assists

A goal names who set it up, with an "A" badge; penalties and own goals never do. For some leagues (the Süper Lig
among them) ESPN's events name only the scorer, while the line-ups say how many assists each player had in the
match. `AssistAttribution` fills the gap where that leaves no doubt: a player with one assist who could have set up
exactly one of the team's goals (on the pitch at the time, not the scorer) set up that one. Anything ambiguous stays
open; the line-ups still mark every player who assisted.

### Possible line-ups

Until a match announces its line-ups (about an hour before kick-off), its Line-ups tab shows possible ones. ESPN
has no predictions, so `ExpectedLineupService` shows each team as it last started: the eleven and formation of its
most recent played match that has a usable line-up. The latest five are tried; competitions that aren't followed
are skipped, and so are matches ESPN has no formation for (all eleven would come out in one row). It is titled
"Possible line-ups" and drawn with a dashed outline; hovering a team's name says which match the eleven is from.
Injuries, suspensions and rotation aren't known. Once the real line-ups are out they replace it.

### Formula 1

"Formula 1" in the menu shows any season since 1950: the races with their winners (and the next race), the drivers'
and the constructors' championship. A race opens with its weekend's sessions in Istanbul time, its result, and the
sprint's if it had one. Links: `/?view=f1&season=1988&tab=drivers`, `/?view=f1&season=2026&race=5`. There is no live
timing: a result appears once the source has it, usually within hours of the finish.

The data comes from [Jolpica-F1](https://github.com/jolpica/jolpica-f1), the successor of the Ergast API. Compared in
December 2026, with real requests and each API's own documentation:

| API | Covers | Free limits | Terms | |
|---|---|---|---|---|
| **Jolpica-F1** | Schedule, results, sprints, both championships, 1950 to today | 4 a second, 500 an hour, no key | Non-commercial, CC BY-NC-SA 4.0, a User-Agent of one's own | **Chosen**: complete, and limits and terms are written down |
| f1api.dev | Much the same, 1950 to today | None found in its documentation | Code under MIT; no terms for the data found | Runner-up |
| OpenF1 | Sessions, laps, telemetry; only since 2023 | 3 a second, 30 a minute; live data is paid | Non-commercial | No history |
| TheSportsDB | Events | 30 a minute, most queries cut short | | Too little for free |
| Ergast | | | | Switched off (404) |

**Profiles and pictures.** A driver or constructor in the standings (or a driver in a race's result) opens a profile:
championships, wins, podiums, poles, fastest laps, races, points and every season (`/?view=f1&driver=hamilton`,
`/?view=f1&team=ferrari`). Two more sources, each with its own HTTP client and pause:

- **Statistics: [F1DB](https://github.com/f1db/f1db)** (CC BY 4.0), a file published after every race. Jolpica has no
  championships by driver, and hardly any fastest laps before 2004. The server fetches the 6 MB file when the first
  profile is opened, keeps what it needs in memory, and asks every 6 hours whether there is a new release. The two
  sources have different ids: drivers are matched by birthday and name, constructors by id or name, with the exceptions
  listed in `F1DbCareers`. The old teams Jolpica splits by engine ("Lotus-Climax") all show the record of the whole team.
- **Pictures**, loaded by the browser from their sites. Whoever drives now, and the present teams, have formula1.com's
  own: portraits in the race suit of the team they drove for in the latest race, and logos without a background. Their
  addresses follow from the names (`Formula1ComPictures`), so they change with the season by themselves; until its first
  race the last season's are shown. Everybody else has Wikipedia's main picture of their article: freely licensed photos
  for drivers, with a link to the author and licence in the profile, and usually the logo for a constructor. A picture
  that can't be loaded gives way to the next one, and at last to initials. formula1.com's pictures and the logos belong
  to their owners, like the clubs' crests: they are neither free nor licensed for this app.

If either fails, the rest of the page is still shown.

`IFormula1DataProvider` hides the source (`Infrastructure/Jolpica`), and `Formula1Service` decides what is asked for:

- **Apart from football:** its own HTTP client, pause after failures, cache and queue. Whatever happens to it, live
  scores and notifications carry on.
- **Few requests:** only when somebody looks, two a second and 400 an hour at most. Past seasons are kept for 7 days, the
  current championships 30 minutes, the calendar 6 hours, a new result 15 minutes (6 hours once it is 3 days old).
- **Failures:** a short `Retry-After` is waited out once and a longer one respected; what failed isn't asked for again
  for a minute, and after three failures in a row the source is left alone for 15 minutes (`FailurePause`). Meanwhile
  the last known data is served with `outdated: true`, which the page says; without any, the answer is a `503` and the
  page offers a retry. The cache is in memory, so a restart empties it.

**Checking it against the real API.** The normal tests never reach the internet. This one does: it goes through the
app's own client and compares finished seasons and careers with known facts, F1DB and Wikipedia included (PowerShell, from `backend/`):

```powershell
$env:F1_LIVE_TESTS = '1'; dotnet test tests/CanliSkor.Infrastructure.Tests --filter JolpicaLive; $env:F1_LIVE_TESTS = $null
```

On a running server, `/api/f1/seasons` answers `200` with the years if the source can be reached and `503` if not. Check
that after deploying too: some sites answer a home connection but not a hosting provider's.

### What can be done with a match

Three buttons at the head of a match's page (`MatchActions.tsx`):

- **Pin**, see [the personal part of the list](#the-personal-part-of-the-days-list).
- **Add to calendar**, for a match to come whose time is set: a link to `GET /api/leagues/{code}/matches/{id}/calendar.ics`, which
  phones and computers open with their own calendar. The entry is two hours long and never holds a score. Added again
  after the match was moved, it takes the old entry's place where the calendar supports that; it doesn't move by itself.
- **Share:** a picture of the match (teams, score or time, scorers), drawn in the browser (`shareCard.ts`), and the link to its page.
  It has no crests or photos: they belong to others. With hidden scores the picture has none either. Phones get their own
  share sheet, other browsers save the picture or copy the link; the Android app can only copy the link.

### Using little data

"Use less data" in the settings (`frontend/src/dataSaver.ts`; on by itself where the browser says so, which only
Chromium does) leaves out every crest, logo and photo, loads no page or answer ahead, and asks a third as often for what
is asked for regularly. Live scores and notifications stay as they are.

### Languages and themes

The settings menu in the header has the language, whether odds are shown, hidden scores, little data and the quiet hours;
the theme has a button of its own. **Language:** English or Turkish; a browser set to Turkish starts in Turkish. Every word the site itself says
lives in `frontend/src/i18n` (`en.ts`, and `tr.ts` typed to have exactly the same keys), dates follow the language, and
so do the match alerts. Names come from ESPN in English; `names.ts` has the Turkish ones for leagues, countries and
Turkish clubs, and what it doesn't know is shown as it arrives. **Theme:** matte anthracite (the default) or light, with
red kept for what is live, open or selected; the colours are tokens at the top of `index.css`, switched by `data-theme`
on `<html>`, which a small script in `index.html` sets before the first paint. The choices are remembered in
localStorage, or in the account of somebody who is signed in.

### The list of matches

- **Filters** over the list (`matchFilter.ts`): all, live, upcoming, finished. A postponed or cancelled match is only
  under "all".
- **Choosing a match** opens its page. Coming back restores the day, the filter and the place in the list. Only the match
  whose page is open is followed in detail (`SubscribeToMatch`); the list itself asks for no match's detail.
- **The column on the right** has what is on now, or else what comes next, and a league's table.
- **A time that isn't set:** ESPN gives such a match a kick-off that only fills the gap. It is marked (`isTimeSet: false`)
  and shown as "Time TBC", and has no calendar entry.
- **Widths:** three columns, two from 1120px down, one from 955px, and the navigation at the bottom from 740px.

### Search

The search in the header (or `/` on a keyboard; a window of its own on phones) finds leagues by name or country, and any
team of the followed leagues by name, ignoring case and accents
("besik" finds Beşiktaş, "sao" finds São Paulo). `GET /api/teams/search?q=` answers from each league's team list
(ESPN's `/{league}/teams`, one call per league on the first search, then cached for a day); a league whose list
can't be loaded is left out. A club that plays in several followed competitions is listed once, under its domestic
league, so its page opens with its league table. Names that start with the query come first; at most 20 results.

## Data source

Football comes from ESPN, described here; Formula 1 from Jolpica-F1 ([above](#formula-1)). Player ratings
come from API-Football if the site has a [key](#player-ratings), else they are calculated from ESPN's statistics.

ESPN's public JSON API (no key required), e.g.
`https://site.api.espn.com/apis/site/v2/sports/soccer/tur.1/scoreboard?dates=YYYYMMDD`.

This is an unofficial, non-commercial hobby project. It is not affiliated with or endorsed by ESPN or by any club,
league or federation; team names, crests and league logos belong to their owners and are shown straight from ESPN's
servers, except the Süper Lig's emblem: ESPN has an old one, so the present one is in `frontend/src/assets`. The
API is undocumented and not offered for third-party use, so the app is deliberately gentle with it (everything is
cached, at most a few requests run at a time) and will be taken down on request.

| League | Code |
|---|---|
| Turkish Süper Lig | `tur.1` |
| Premier League | `eng.1` |
| La Liga | `esp.1` |
| UEFA Champions League | `uefa.champions` |
| UEFA Europa League | `uefa.europa` |
| UEFA Conference League | `uefa.europa.conf` |
| UEFA Nations League | `uefa.nations` |
| CONMEBOL Libertadores | `conmebol.libertadores` |
| CONMEBOL Sudamericana | `conmebol.sudamericana` |
| Argentine Liga Profesional | `arg.1` |
| Brazilian Série A | `bra.1` |
| Colombian Primera A | `col.1` |
| Chilean Primera División | `chi.1` |
| International friendlies | `fifa.friendly` |

### When ESPN fails

- **What is known stays.** The list, the open pages and the live connection go on with the last good data. An error that
  comes with status 200, or an answer without a list of matches, counts as a failure, never as a day without matches.
- **Slow or silent:** whoever can be shown an older copy waits 4 seconds for a new one (`ProviderMisses.PatienceWithCopy`),
  and for the next 20 seconds nobody waits at all. Without a copy the request takes as long as ESPN's timeouts and retries.
- **Turned away (401, 403, 429):** the same isn't asked again for a minute, not even for live scores
  (`FootballDataProviderException.IsRefusal`), and a 429 isn't retried within the request.
- **A penalty shoot-out** isn't part of the events: ESPN's commentary has its penalties, and only the ones not scored
  would look like misses in the match. Who won it isn't shown yet; the score stays that after extra time.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned in `backend/global.json`)
- [Node.js](https://nodejs.org/) 22+ for the frontend

## Run

```bash
cd backend
dotnet test                                   # run all tests
dotnet run --project src/CanliSkor.Api        # http://localhost:5272
```

In a second terminal:

```bash
cd frontend
npm install
npm test                                      # unit tests
npm run dev                                   # http://localhost:5173
```

The Vite dev server proxies `/api` and `/hubs` (including WebSockets) to the backend, so the browser only talks to one
origin and no CORS setup is needed.

### Tests

```bash
dotnet test backend                           # everything that needs nothing from outside
npm --prefix frontend run lint
npm --prefix frontend test
```

The tests never call a provider: they use saved answers and fake HTTP handlers. Two kinds are skipped unless asked for:

- **Database tests** (migrations up and down, old rows, an outage, and everything about accounts from registering to
  deleting, transfers and notifications included, with a mail service that only pretends) run on a PostgreSQL of your
  own, named in `TEST_DATABASE_URL`, e.g. `postgresql://postgres:postgres@localhost:5432/postgres`. Each test creates
  a database of its own; what a run leaves behind, the next one drops. Only an address on this computer is accepted, so they can't reach the live one. CI
  runs them on a throwaway server.
- **Formula 1 against the real sources:** `F1_LIVE_TESTS=1`.

Known security holes in packages, as CI checks them:

```bash
npm --prefix frontend audit
dotnet list backend/CanliSkor.sln package --vulnerable --include-transitive
```

## Deploy (Docker)

One image holds the whole app: a multi-stage build compiles the React app, publishes the backend with the UI in
`wwwroot`, and runs it on the slim ASP.NET runtime image as a non-root user.

```bash
docker compose up --build                     # http://localhost:8080
# or
docker build -t canliskor . && docker run -p 8080:8080 canliskor
```

UI, REST API and SignalR hub share one origin, so production needs no CORS either. Vite's content-hashed files under
`/assets` are cached for a year (`immutable`); `index.html` is served with `no-cache`, so a new deploy is picked up
on the next page load. `dotnet publish` puts a Brotli and a gzip copy beside each of them, and `StaticFrontend` sends
those: about half of what compressing on the way out came to, at no cost for the processor.
`GET /health` says whether the process is alive and nothing more (Render restarts the service if it isn't).
`GET /health/ready` says whether there is anything to show yet: `503` with `"status": "starting"` until every league has been
asked for, then `200`. Neither touches the database.
Settings can be overridden with environment variables, e.g. `Polling__LiveInterval=00:00:20`.

### Hosting on Render (free plan)

`render.yaml` describes one free web service built from the Dockerfile. In Render: sign in with GitHub, then
**New > Blueprint**, pick this repository and **Apply**. Every push to `main` redeploys. A free service is stopped
after about 15 minutes without visitors and needs up to a minute to start again on the next visit. To prevent that,
the app requests its own public address (`/health`) every 5 minutes while it runs on Render (`KeepAliveWorker`), so
it stays up around the clock. That uses about 744 of the 750 free hours Render gives a workspace per month, which
leaves no room for a second free service. [Render's rules](https://render.com/acceptable-use) don't mention such requests,
neither allowing nor forbidding them, but do forbid getting around usage limits, and Render may stop a service without
notice: whoever runs the site decides whether to keep this on (read on 2026-12-27). To switch it off, or before adding a second service, set the environment variable `KeepAlive__Enabled=false`
on this service in Render (or set `KeepAlive:Enabled` to `false` in `appsettings.json`). The service then sleeps
again when idle; while stopped it doesn't poll, so the first page after a wake-up fills in as the first poll completes.

What the free plan means, and no code can change ([Render](https://render.com/docs/free)):

| What happens | What it means here |
|---|---|
| Asleep after 15 minutes without a visitor, if keep-alive is off | About a minute until the first page; no notifications while asleep |
| Restarted at any time, and at each deploy | Open pages reconnect by themselves. What was scored in between is on the page but isn't announced |
| 750 hours a month, a tenth of a processor and 512 MB of memory | One service; caches are bounded (`ExpiringMap`) |
| Suspended when the month's traffic is used up, or for unusually much traffic to other services | Only what is due is fetched, and nothing twice (`EspnDayCache`, `OnDemandFetchGate`) |
| Neon puts the database to sleep when nobody uses it | The first sign-in or change of notifications afterwards waits for it; scores don't |

So **notifications can be late or missing**, and nothing here promises otherwise.

**One server only.** Everything that is live is in this process's memory. Should there ever be two, these need another
home first: the scores (`IMatchStore`) and who polls them (`ScoreboardPollingWorker`), what has been sent
(`NotificationLog`) and who sends it (`MatchNotificationWorker`), the subscribers in memory (`PushSubscriberRegistry`), the
SignalR groups (a backplane, and `MatchViewerRegistry`), the rate limits, and Formula 1's hourly request budget.

Without Docker: `npm run build` in `frontend/`, copy `frontend/dist/*` into `backend/src/CanliSkor.Api/wwwroot/`,
then `dotnet publish backend/src/CanliSkor.Api -c Release`. Start from an empty `dist`/`wwwroot`, because stale
assets from earlier builds would be published too. If you delete `wwwroot` afterwards, also delete
`backend/src/CanliSkor.Api/obj/Release`: the build keeps a manifest pointing at it, and the app won't start without it.

## CI

`.github/workflows/ci.yml` runs on every push to `main`, on pull requests and once a week:

| Job | What it checks |
|---|---|
| Backend | Release build with warnings as errors, all .NET tests, the database ones on a throwaway PostgreSQL |
| Frontend | `oxlint`, Vitest, production build |
| Dependency audit | `npm audit` and NuGet's audit: known security holes in direct and indirect packages |
| Docker | Builds the image (layer cache via GitHub Actions), starts it and checks `/health`, `/` (with its security headers) and `/api/leagues` |

The Docker job only runs once both test jobs pass. The image is built but not pushed anywhere. Dependabot
(`.github/dependabot.yml`) proposes small package updates once a month; nothing is merged by itself.

### How the frontend stays in sync

`frontend/src/live/liveSession.ts` has all of it, without React, so it can be tested with a clock of its own.

- **The scores first.** `GET /api/matches` is asked for before anything is drawn; nobody waits for the live connection
  to see the matches. Trouble with that connection never empties the page.
- **Then the live connection.** Once it is there and the server knows which leagues to send, the day is loaded again, so
  nothing that happened in between is missed. The same after every reconnect (groups are per connection). Updates that
  arrive while a load is on its way are put on top of its answer.
- **Reconnecting** takes 1 second, then 2, 4 and so on up to 30, each a little shorter by chance, so that pages which
  lost the server together don't all come back in the same moment.
- **Without a live connection** the day is asked for every 15 seconds while a match is in play and every minute
  otherwise. The badge on top says so.
- **Nobody looking.** A page in the background doesn't ask, and gives its connection up after five minutes; the Android
  app does at once. Coming back it loads and connects again. Only a browser without push stays connected, as its alerts
  come from the page itself.
- At Istanbul midnight the page loads the new day. Until six in the morning yesterday's games that are still running are
  merged in from `/live`.

### What the page downloads

- The first download has what the day's scores need. Every other page is a file of its own (`pages.ts`, `lazyPage.tsx`),
  fetched when it is opened; those of football also once the scores are there and the network is free. React is in a
  file of its own too, which stays in the visitor's cache when the site is updated.
- A page left open during an update asks for files that are gone; it then loads itself anew, once (`newVersion.ts`).
- Crests, flags and competition logos come from ESPN in the size they are shown in (`pictureSize.ts`), at about a tenth
  of the original's size.
- The typeface (Inter, under the Open Font License) comes from the site itself (`fonts.css`).
- What was loaded is kept for five minutes and never more than a hundred answers (`useFetch.ts`, `expiringCache.ts`).

## API

| Endpoint | Description |
|---|---|
| `GET /health` | Liveness check (`Healthy`) |
| `GET /health/ready` | `{ status, scores, missingLeagues, notifications }`: is there anything to show yet (`200`) or not (`503`) |
| `GET /api/leagues` | Followed league codes, in display order |
| `GET /api/matches` | Today's matches (Istanbul date), grouped by league: `{ date, leagues, completeness, missingLeagues, version }`. The `ETag` changes with the content, so asking again for the same costs next to nothing (`304`) |
| `GET /api/matches?date=2026-10-10` | Another day, up to 7 days back or ahead (else `400`) |
| `GET /api/matches/live` | Matches currently in play |
| `POST /api/matches/feed` | The season's matches of several teams and leagues in one list. Asks and changes nothing; a `POST` only because the question can be long: `{ teams: [{ leagueCode, teamId }], leagues: ["tur.1"] }`. The answer: `{ matches, competitions, missingTeams, missingLeagues }`, the last two for what couldn't be had |
| `GET /api/leagues/{code}/matches/{id}` | One match with its events, statistics and line-ups (`404` if unknown, `503` if ESPN is down and nothing is cached) |
| `GET /api/leagues/{code}/matches/{id}/analysis` | Shots and corners with their minutes: `{ source, actions, seen, lastUpdatedUtc }`. `source` is `Commentary` (the whole match), `Observed` (timed by our server; `seen` has the parts it saw, `[{ from, to }]`) or `null` if nothing is known. Each action `{ type, side, clock, player, playerId, x, y, isPenalty, expectedGoals }` with `type` one of `Goal`, `ShotOnTarget`, `ShotOffTarget`, `ShotOnWoodwork`, `ShotBlocked`, `OtherShot`, `Corner`; `x` is 100 at the opponent's goal line, `y` 0 at the shooting team's right touchline |
| `GET /api/leagues/{code}/matches/{id}/calendar.ics` | The match as a calendar entry (`text/calendar`), without its score; `404` for one that is postponed, cancelled or has no time yet |
| `GET /api/leagues/{code}/matches/{id}/comparison` | Both teams' season before the match: `{ home, away }`, each `{ rank, all, atVenue, cleanSheets, scoreless, last }`; both `null` with fewer than three matches or without a table |
| `GET /api/leagues/{code}/matches/{id}/expected-lineups` | Possible line-ups for a match without announced ones: `{ home, away }`, each `{ lineup, basedOn }` (the eleven as in the match detail's line-up, and the earlier match it is from) or `null` if nothing is known; both `null` once the real line-ups are out |
| `GET /api/competitions` | Followed leagues with their names: `[{ code, name }]` |
| `GET /api/leagues/{code}/standings` | The league table: `{ leagueCode, leagueName, groups, lastUpdatedUtc }`; each group `{ name, rows }`, each row `{ rank, team, played, wins, draws, losses, goalsFor, goalsAgainst, goalDifference, points, note, noteColor }`. No groups if the competition has no table |
| `GET /api/leagues/{code}/standings/live` | The [live table](#live-table): `{ groups, counted, notCounted, lastUpdatedUtc }`, each group `{ name, rows }`, each row `{ row, change, isLive }` with `row` as above and `change` the places gained; `204` if there is nothing to add to the official one |
| `GET /api/leagues/{code}/standings/form` | The same teams by the season's results: `{ leagueCode, groups, lastUpdatedUtc }`, each group `{ name, teams }`, each team `{ team, all, home, away, lastTen, lastFive, cleanSheets, scoreless, last }` (`404` if the league isn't followed) |
| `GET /api/leagues/{code}/leaders/{group}` | [Leaders](#player-form-and-leaders), `group` one of `rates`, `shooting`, `play`, `discipline`: `{ leagueCode, boards, lastUpdatedUtc }`, each board `{ kind, entries, minMinutes }`, each entry `{ playerId, playerName, team, position, value, total, minutes, photoUrl }` (cached 3 hours) |
| `GET /api/teams/search?q=gala` | Teams whose name contains the query (two characters or more): `[{ league: { code, name }, team }]` |
| `GET /api/leagues/{code}/fixtures` | The league's matches still to be played, this month and next, soonest first: `{ leagueCode, leagueName, matches, lastUpdatedUtc }` (cached 30 minutes) |
| `GET /api/leagues/{code}/season` | The league's full current season (results, in-play and upcoming matches) in kickoff order (cached 30 minutes, overlaid with live scoreboards) |
| `GET /api/leagues/{code}/teams/{teamId}` | A team: `{ team, isNationalTeam, standingSummary, stadium, stadiumCity, recentMatches, upcomingMatches, competitions, lastUpdatedUtc }`. Matches have the same shape as in `/api/matches` and cover every competition the team plays in; `competitions` names them (`[{ code, name }]`) |
| `GET /api/leagues/{code}/players/{playerId}` | A player: `{ id, name, jersey, position, nationality, flagUrl, age, heightCm, team, competitions, lastUpdatedUtc }`; each competition `{ name, leagueCode, teamName, starts, substituteAppearances, goals, assists, shots, shotsOnTarget, yellowCards, redCards, foulsCommitted, foulsSuffered, offsides, cleanSheets, saves, goalsConceded }` (the last three for goalkeepers only; `404` if unknown) |
| `GET /api/leagues/{code}/players/{playerId}/form` | A player's [form](#player-form-and-leaders) in one competition: `{ leagueCode, playerId, season, lastTen, lastFive, matches, lastUpdatedUtc }`. The three are totals with `matches`, `starts` and `minutes`; what isn't counted there is `null`. Each match `{ match, teamId, numbers }` (cached 30 minutes, `404` if unknown) |
| `POST /api/players` | Who a few players (10 at most) are and play for now. Asks and changes nothing: `{ players: [{ playerId, leagueCode }] }` gives `{ players: [{ playerId, name, jersey, position, team }], ratings }`, without those who couldn't be found in time; `ratings` says whether there are any here |
| `GET /api/leagues/{code}/teams/{teamId}/squad` | A team's squad: `{ teamId, teamName, players, lastUpdatedUtc }`, each player `{ id, name, jersey, position, age, nationality }` (`404` if unknown, `503` if ESPN is down and nothing is cached) |
| `GET /api/f1/seasons` | Formula 1 seasons, newest first: `{ seasons }`. This and the other `/api/f1` answers also have `lastUpdatedUtc` and `outdated` (`503` if the source is down and nothing is cached) |
| `GET /api/f1/seasons/{year}/races` | The season's races: `{ season, races }`, each `{ round, raceName, circuit, locality, country, date, start, status, sessions, winners }` with `status` one of `Upcoming`, `InProgress`, `Finished`; `start` is `null` before 2005 |
| `GET /api/f1/seasons/{year}/races/{round}` | One race: `{ season, race, results }`, each result `{ position, outcome, driver, team, number, grid, laps, lapsBehind, points, time, reason, fastestLap }`; no results until they are known (`404` if there is no such race) |
| `GET /api/f1/seasons/{year}/races/{round}/sprint` | The same for the sprint (`404` if there is none) |
| `GET /api/f1/seasons/{year}/standings/drivers` | `{ season, rows }`, each row `{ position, driver, teams, points, wins }`; `position` is `null` for an unranked driver |
| `GET /api/f1/seasons/{year}/standings/constructors` | `{ season, rows }`, each row `{ position, id, team, points, wins }`; no rows before 1958 |
| `GET /api/f1/seasons/{year}/pictures/drivers`, `.../pictures/constructors` | `{ pictures }`: by driver or constructor id a list of `{ url, darkUrl, pageUrl }`, best first; `darkUrl` is another version for a dark page, `pageUrl` names the author and licence |
| `GET /api/f1/drivers/{id}` | `{ driver, born, died, countryCode, pictures, career, careerMissing }`; `career` is `{ totals, titleYears, seasons }`, or `null` without statistics (`careerMissing: true` if they couldn't be loaded); `pictures` as above (`404` for an unknown id) |
| `GET /api/f1/constructors/{id}` | `{ id, team, countryCode, pictures, career, careerMissing }`, in the same way |
| `GET /api/auth/session` | Who is signed in: `{ accounts, registration, contactEmail, user, csrfToken }`; `user` is `null` for a guest |
| `GET /api/auth/csrf` | `{ csrfToken }`, a fresh copy for the header `X-CSRF-Token` |
| `POST /api/auth/register`, `.../resend-verification`, `.../forgot-password` | `202` whatever the address; the rest is in the mail |
| `POST /api/auth/verify-email`, `.../login` | `{ user, csrfToken, token }`; `token` is for the Android app only, a browser gets the cookie |
| `POST /api/auth/reset-password`, `.../change-password`, `.../logout`, `.../logout-all` | See [Accounts](#accounts) |
| `GET /api/me`, `GET /api/me/bootstrap` | The account; and everything a page needs after signing in, in one answer |
| `PATCH /api/me/preferences` | Language, theme, odds; only what is sent changes. With an old `version`: `409`, code `changed_elsewhere` |
| `GET /api/me/favorites`, `PUT`/`DELETE .../teams/{teamId}`, `.../leagues/{code}`, `.../players/{playerId}` | The account's favourites. Repeating one changes nothing. A player's `PUT` has `{ leagueCode, alerts, muted }`; without `alerts` it is all of them |
| `PUT`/`DELETE /api/me/matches/{matchId}/preference` | A match picked or muted, until a day after its kickoff |
| `GET /api/me/sessions`, `GET /api/me/devices`, `DELETE .../{id}` | Where the account is signed in or notified, and ending that |
| `PUT /api/me/push/{id}` | Makes a subscription the account's; needs `X-Push-Secret` too. `404` if the two don't belong together or it is another account's |
| `POST /api/me/live` | `{ connectionId }`: this page's live connection hears `AccountChanged` from now on |
| `POST /api/me/import` | Takes favourites and settings over from a device: `{ added, rejected }`. The same `importId` counts once and gets the same answer |
| `GET /api/me/export`, `DELETE /api/me` | All of the account's data as a file; deleting it (needs the password) |
| `GET /api/push/key` | Server's VAPID public key (`{ publicKey }`) for Web Push subscriptions |
| `POST /api/push/subscriptions` | Registers a browser: `{ status: "active", id, secret, storage }`. For the app's Firebase `token`: `202 { status: "verify" }`, id and secret come as a silent message. `409` if the address belongs to another subscription |
| `PUT /api/push/subscriptions/{id}` | Changes it: address, teams, matches, muted matches, players (`[{ id, alerts }]`, 100 at most), language, `quietHours` (`{ from, to }`, two different hours from 0 to 23, else `400`; left out for none), `hideScores`. Needs the header `X-Push-Secret`; answers `{ storage }`, or `404` if id and secret don't belong together |
| `DELETE /api/push/subscriptions/{id}` | Ends it (`204`); needs the header `X-Push-Secret` |

`storage` is `stored` (in the database), `pending` (in effect, the database couldn't be reached; status `202`) or
`memory` (the server has no database). The three are rate-limited, their body is capped at 32 KB (`413`), and nothing
secret is ever part of an address.

Everything under `/api/me` needs a session (`401`, code `signed_out`) and only ever sees that session's own account: somebody
else's session or device is `404`. Refusals have a `code` to go by, e.g. `invalid_credentials`, `email_unverified`, `csrf`,
`too_many_attempts`, `mail_unavailable`, `no_accounts`, `unavailable`. These answers are never cached (`no-store`), and
their requests are capped at 8 KB (import: 64 KB).

Kickoff times are returned in Istanbul time (`2026-10-09T20:00:00+03:00`), statuses as strings
(`Scheduled`, `Live`, `HalfTime`, `Finished`, `Postponed`, `Cancelled`), `score` is `null` before kickoff, and
`venue` is the stadium (`null` if ESPN has none). `isTimeSet` is `false` while only the day is certain.
Each league includes `lastUpdatedUtc` so clients can detect stale data.

A match detail is `{ match, events, stats, lineups, lastUpdatedUtc }`. Events are in match order:
`{ type, clock, side, player, relatedPlayer }` with `type` one of `Goal`, `PenaltyGoal`, `OwnGoal`, `YellowCard`,
`RedCard`, `Substitution`; `side` (`Home`/`Away`) is the team the event counts for, so an own goal is on the side of
the team that benefits. `relatedPlayer` is the assist provider or the player going off. `stats` are
`{ type, home, away }` for `Possession` (percent), `Shots`, `ShotsOnTarget`, `Corners`, `Fouls`, `Offsides`,
`YellowCards`, `RedCards`, `Saves`; empty before kickoff.

`lineups` is `{ home, away }` or `null`. Each team is `{ formation, shirtColor, rows, bench }`: `rows` is the
starting eleven, goalkeeper's row first, then defence to attack, each row from the team's own left to right; `bench`
is every substitute. A player is `{ id, name, shortName, jersey, position, cameOnAt, wentOffAt, sentOffAt, minutesPlayed, stats }` with
`position` one of `Goalkeeper`, `Defender`, `Midfielder`, `Forward` (`null` for an unused substitute) and `stats`
`{ goals, assists, shots, shotsOnTarget, foulsCommitted, foulsSuffered, offsides, yellowCards, redCards, ownGoals,
saves, goalsConceded }`, where `goalsConceded` counts goals conceded while the player was on the pitch.

### Real-time: SignalR hub `/hubs/live-scores`

| Direction | Name | Payload |
|---|---|---|
| client → server | `SubscribeToLeagues(leagueCodes)` | All of a page's leagues at once, e.g. `["tur.1", "eng.1"]`; unknown leagues are rejected |
| client → server | `SubscribeToLeague(leagueCode)` | One league. For apps installed before `SubscribeToLeagues` existed |
| client → server | `UnsubscribeFromLeague(leagueCode)` | |
| server → client | `MatchUpdated` | `{ match, scoreChanged, statusChanged }` |
| server → client | `MatchListChanged` | `{ leagueCode, date }`: that day's list of matches is another one, load it again |
| client → server | `SubscribeToMatch(leagueCode, matchId)` | The client has this match's page open (at most 4 per connection) |
| client → server | `UnsubscribeFromMatch(leagueCode, matchId)` | |
| server → client | `AccountChanged` | Nothing. Only to connections of the account that was changed, see [Accounts](#accounts) |
| server → client | `MatchDetailUpdated` | The full match detail, same shape as `GET /api/leagues/{code}/matches/{id}`; sent while the match is in play, after each poll that brought something new and at least every 30 seconds |

`match` has the same shape as in the REST API. Both flags `false` means only the clock moved.
Recommended client flow: load `GET /api/matches`; connect, subscribe, load it again and apply updates on top.

## Configuration

`backend/src/CanliSkor.Api/appsettings.json`:

```json
"Football": { "Leagues": [ "tur.1", "eng.1", "esp.1", "uefa.champions", "uefa.europa", "uefa.europa.conf", "uefa.nations", "conmebol.libertadores", "conmebol.sudamericana", "arg.1", "bra.1", "col.1", "chi.1", "fifa.friendly" ] },
"Polling": {
  "LiveInterval": "00:00:05",
  "IdleInterval": "00:15:00",
  "KickoffLeadTime": "00:05:00",
  "ErrorRetryInterval": "00:01:00"
}
```

Formula 1 needs no key and no setting; these are the defaults:

```json
"Jolpica": {
  "BaseUrl": "https://api.jolpi.ca/ergast/f1/",
  "UserAgent": "LiveScoresApp/1.0",
  "MaxRequestsPerHour": 400
}
```

[Player ratings](#player-ratings) from API-Football, only with a key (`API_FOOTBALL_KEY`, only ever as an environment
variable):

```json
"ApiFootball": {
  "Enabled": true,
  "Leagues": [ "tur.1" ],
  "Interval": "00:05:00",
  "KeepUnused": 20
}
```

`Leagues` may name `tur.1` and `eng.1`, the more important one first. They share the day's requests.

Our own ratings:

```json
"PlayerRatings": {
  "Own": true
}
```

Jolpica asks each app to send a name and version of its own. To use another, change `UserAgent` or set the environment
variable `Jolpica__UserAgent` (on Render under Environment), in the form `Name/1.0`.

Options are validated at startup; invalid values stop the app with a clear error.

### Environment variables

Every setting above can also be set as an environment variable (`:` becomes `__`). These are the ones that matter for
running the site; [`.env.example`](.env.example) lists them with made-up values. Nothing reads a `.env` file by itself:
it is only a git-ignored place to keep them. None of them may ever get a name starting with `VITE_`: those are built into the
page, where everybody can read them.

| Name | Needed? | What for |
|---|---|---|
| `DATABASE_URL` | for accounts (with `Encryption__Key`), and notifications that survive a restart | `postgresql://user:password@host/database`. A secret |
| `Push__Secret` | in production | The Web Push keys are derived from it; a new value makes every browser subscribe anew. A secret, made up by Render |
| `Firebase__ServiceAccount` | for the Android app | The service-account key, the whole JSON text. A secret |
| `MIGRATION_DATABASE_URL` | no | The database owner's address, only for migrations, if the server's own role [may not change tables](#a-role-with-fewer-rights). Neon's direct address, without `-pooler`. A secret |
| `Encryption__Key` | in production, and for accounts | 32 characters or more of random text; encrypts the notification addresses in the database. **Lost means unreadable:** keep a copy. Without it they are stored as before, unencrypted. A secret |
| `Encryption__PreviousKeys__0`, ... | only while changing the key | The key from before; what is still encrypted with it is read and written anew. A secret |
| `Email__Provider`, `Email__ApiKey`, `Email__From` | for registering and forgotten passwords | `brevo` or `resend`, its API key (a secret), and a sender address confirmed there |
| `Email__FromName` | no (`CanlıSkor`) | The name mails come from |
| `Accounts__ContactEmail` | in production | Whom visitors can write to about their data. Public: the privacy notice shows it |
| `Accounts__SiteUrl` | only with a domain of one's own | Where the links in mails lead. On Render its own address is known (`RENDER_EXTERNAL_URL`) |
| `Accounts__...` | no | Every other time and limit in `AccountOptions.cs`, e.g. `Accounts__SessionIdle`, `Accounts__MailsPerDay`, `Accounts__KeepUnverified` |
| `Database__MigrateOnStart` | no (`false`) | `true` applies missing migrations when the server starts |
| `Site__Hosts__0`, `__1`, ... | only with a domain of one's own | Further names the site answers to. Render's own name is known (`RENDER_EXTERNAL_HOSTNAME`) |
| `Proxy__KnownNetworks__0`, ... | only if the log asks for it | Networks the host's proxies call from, e.g. `10.0.0.0/8` |
| `Security__CspReportOnly` | no (`false`) | `true`: the browser only reports what the content security policy would block |
| `Portraits__SportsDbApiKey` | no (`123`) | TheSportsDB's key. The default is their public key for everybody, not a secret |
| `API_FOOTBALL_KEY` | no | API-Football's key, for [player ratings](#player-ratings). Without it the ratings are our own. Whoever runs the site answers for having the rights to show API-Football's. Goes to `v3.football.api-sports.io` in a header and nowhere else. A secret |
| `ApiFootball__Enabled` | no (`true`; `false` in development) | `false` asks API-Football nothing, key or not |
| `PlayerRatings__Own` | no (`true`) | `false` shows no [ratings](#player-ratings) of our own |
| `KeepAlive__Enabled` | no | `false` lets the free service go to sleep |
| `TEST_DATABASE_URL` | tests only | A PostgreSQL on this computer for the database tests |

## Database and migrations

The notification subscribers and the accounts are kept in the database; scores never are. Its schema is a list of numbered SQL files in
`backend/src/CanliSkor.Infrastructure/Storage/Migrations`, built into the server; the table `schema_migrations`
remembers which ones a database has had.

| Migration | What it does |
|---|---|
| `0001_push_subscribers` | The table as servers before migrations made it themselves. Changes nothing where it exists; there is no way back, as that would delete the subscribers |
| `0002_push_ownership` | Adds `id` (filled in for everybody) and `secret_hash`. Nothing existing is changed or removed |
| `0003_accounts` | New tables: `users`, `user_preferences`, `devices`, `user_sessions`, `auth_tokens`, `user_favorite_teams`, `user_favorite_leagues`, `user_match_preferences`, `data_imports` |
| `0004_push_subscriptions` | New table for subscribers with encrypted addresses. `push_subscribers` stays: with an `Encryption__Key` the server copies its rows over at each start, and the old ones are left alone |
| `0005_followed_players` | A column with followed players on both tables of subscribers, and the new table `user_favorite_players`. Nothing existing is changed or removed |
| `0006_device_settings` | Three columns on both tables of subscribers: the quiet hours and whether scores are hidden. Nothing existing is changed or removed |

```bash
export DATABASE_URL=postgresql://user:password@host/database
cd backend/src/CanliSkor.Api
dotnet run -- migrate status                         # which ones are missing
dotnet run -- migrate up                             # apply them
dotnet run -- migrate down 0006_device_settings      # take the latest one back
```

- `up` can be repeated safely. Each migration runs in one transaction, so it applies as a whole or not at all, and two
  servers starting together wait for each other.
- **The server doesn't change the schema by itself.** Where a migration is missing it still reads all subscribers and
  notifies them, but it can't store changes; the log then says so, and those answers are `pending`. `Database__MigrateOnStart=true` makes
  it apply them at startup. Render's free plan has no shell and no step before a deploy, so either that, or the command run from your
  own computer.
- **Going back to an older version** needs no migration: it doesn't look at the new tables, and accounts stay where they
  are until the newer version is back. It uses `push_subscribers`, so it doesn't know who subscribed or changed something
  while the encrypted table was in use; those browsers register again when they next open the site.
- Without `0005` alone everything but players is stored as ever, and the log says what is missing: a guest's players are
  then only in memory, until each browser sends them again, and an account can't follow any (`503`). It can be applied
  before or after the deploy; the version before it works with it too.
- Without `0006` alone the same holds for quiet hours and hidden scores: they work, but after a restart the server only knows
  them again once the device opens the site.
- `down` refuses to take `0003` or `0004` back while there are accounts or subscriptions in them, and `0005` while accounts
  follow players, as that would delete them.
- The server's certificate and name are always checked (`verify-full`), whatever `sslmode` the address asks for; an
  address asking for an unencrypted connection stops the server. The one exception is a database on this computer while developing.

The server uses at most 5 connections and closes idle ones after 30 seconds, so the free database can go to sleep. While
nobody is signed in, only its own daily clean-up and changes to notifications wake it. Scores and health checks never do.
At a start the server logs how long opening the first connection took and, apart from that, how long reading did.

### A role with fewer rights

By default the server uses the database owner's address. To let it only read and write rows, run
[`backend/database/app-role.sql`](backend/database/app-role.sql) once in Neon's SQL editor (after `migrate up`, with a
password of your own), then set `DATABASE_URL` to the new role and `MIGRATION_DATABASE_URL` to the owner. The owner's
address is then still known to the server if it migrates at the start; without that, leave it out and migrate from your own computer.

Each query on an account's data names the account, and tests check that two accounts can't reach each other's. Row-level
security in the database is not used: the server would have to tell the database who is asking on each connection.

### Backup and recovery

Before every deploy with a new migration, and now and then:

```bash
pg_dump --format=custom --no-owner --file=canliskor.dump "$OWNER_URL"      # PostgreSQL's own tool, as new as the server
pg_restore --no-owner --exit-on-error --dbname="$EMPTY_DATABASE_URL" canliskor.dump
```

The file holds people's e-mail addresses: keep it encrypted, not in this folder, and delete it when it is no longer
needed. A deleted account is still in older backups, so delete it again after restoring one. Notification addresses in it are of
no use without the `Encryption__Key`, which has to be kept separately. Neon can also go back to an earlier moment; how far
depends on its plan, see its console.

### What is kept, and for how long

| What | Until |
|---|---|
| Account, its settings and favourites | Its owner deletes it |
| Account never confirmed | 7 days |
| Sessions and mailed links that are over | 7 days after |
| A picked or muted match | 24 hours after kickoff |
| Notification address | Switched off, signed out (if it was the account's), refused by the push service, or not seen for a year |
| Quiet hours and hidden scores of a device | With its notification address |
| Pins, settings and past notifications (7 days, 50 at most) | On the visitor's device only |
| Visitors' IP addresses | In memory only, for the limits; never in the database or the server's own log |

`CleanUpWorker` deletes these two minutes after each start and then daily, in small portions. A start makes up for days
the free server slept through, so no paid cron job is needed. All of these are settings (`Accounts__Keep...`).

## Personal data

Who handles what, for the privacy notice (`frontend/src/account/privacyText.ts`):

| Who | What | Why |
|---|---|---|
| Render (region Frankfurt) | Every request, with IP address | Runs the server |
| Neon (region: see its console) | Accounts, sessions, favourites, notification addresses (encrypted) | The database |
| Brevo or Resend | E-mail address and the mail's text, link included | Sends the mails |
| Google Firebase, and Apple's, Google's or Mozilla's push service | Address of the phone or browser; a browser's notifications are encrypted, the app's are not | Brings the notifications |
| ESPN, Wikipedia, Formula 1 and other picture sources | The visitor's IP address, as the browser loads pictures from them | Pictures |

The notice is a **draft, not legal advice**. Whoever runs the site has to decide, best with a lawyer: who is named as
responsible, on what grounds data goes to companies outside Turkey (KVKK art. 9), how long to keep it, and from what age one may
register. That the site earns nothing is no exemption by itself.

## Security

| What | How | Where |
|---|---|---|
| Who may change a subscription | Id and secret, see [above](#notifications-with-the-site-closed-kick-off-reminder-and-line-ups) | `PushSubscriberRegistry`, `OpaqueToken` |
| Which visitor a request is from | Render's `CF-Connecting-IP`, believed only on Render and only from a proxy; `X-Forwarded-Proto` likewise. A header a visitor made up counts for nothing | `Security/VisitorAddress.cs` |
| Rate limits | Per visitor (IPv6: per /64 network) and minute: reading 300, pages that may ask a provider 120, players 30, notifications 30, new subscriptions 10. 100 live connections at once, and a limit on what each may ask | `Security/RateLimits.cs`, `HubCallLimit` |
| Names | The site answers to its own names only (`400`); `/health` to any | `Security/SiteAccess.cs` |
| Other sites | May not read the API (CORS: the Android app only), change anything or open a live connection (`Origin` is checked, `403`) | `Security/SiteAccess.cs` |
| Cross-site request forgery | `SameSite=Lax`, the `Origin` check above, and a token per session in `X-CSRF-Token` for every change made with the cookie | `Security/CsrfProtection.cs` |
| Whose a device's notifications are | Session and the subscription's secret together; ends with the session, never passed on | `PushEndpoints.LinkAsync`, `PushSubscriberRegistry` |
| Live messages about an account | Carry no data, and go only to connections that showed a session of it | `Hubs/AccountConnections.cs` |
| Sessions and mailed links | 256 random bits, only their hash stored; mailed ones work once, travel behind the `#` (so in no server's log) and leave the address bar at once | `OpaqueToken`, `SessionAccess`, `linkToken.ts` |
| Guessing passwords | Per visitor 10 a minute, and 10 per account in 15 minutes; from everywhere together 50 per account in 15 minutes | `Security/PasswordAttempts.cs` |
| Finding out who has an account | Same answer and same work whether or not there is one | `AccountService` |
| Filling mailboxes | Per visitor 6 requests in 15 minutes; per account one a minute and 5 a day; 80 a day in all | `RateLimits`, `AccountOptions` |
| Notification addresses in the database | AES-256-GCM, found again by a hash | `Storage/DataEncryption.cs` |
| Browser rules | Content security policy (own scripts only, named picture hosts), HSTS, no framing, no camera and so on. A new picture host must be added to `ImageHosts` | `Security/SecurityHeaders.cs` |
| Size of a request | 64 KB, 8 KB for accounts, checked before anything is read | `ApiHardening.cs` |
| Where the server itself calls | Every client has a list of hosts, https only; redirects are checked against it; answers have a size limit | `Http/AllowedHosts*.cs` |
| How often it calls | A budget per provider and minute, with a share of its own for the live scores; API-Football's by the day as well | `Http/RequestBudget.cs`, `ApiFootballQuota` |
| Logs | No e-mail address, password, session, push address, token, secret, connection address or provider answer; a repeated problem is logged a few times only | `WebPushSender`, `FcmPushSender`, `RepeatedLogSampler` |

To change the content security policy, start with `Security__CspReportOnly=true`, open every kind of page and look at
the browser's console.
