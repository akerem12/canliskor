-- Players somebody follows. Only adds: existing rows keep everything, and the version before this one keeps working on
-- the tables (it leaves the column alone).

-- What to tell a visitor's device about which player: the player's id, and a number with one bit for each kind of
-- notification (PlayerAlerts). An account's devices go by the table below.
alter table push_subscribers add column if not exists player_alerts jsonb not null default '{}';
alter table push_subscriptions add column if not exists player_alerts jsonb not null default '{}';

-- By the data source's id for the person, so it stays the same one after a transfer. The league is only where to look
-- the player up.
create table user_favorite_players (
    user_id     uuid not null references users (id) on delete cascade,
    player_id   text not null check (player_id ~ '^[0-9]{1,15}$'),
    league_code text not null check (length(league_code) between 1 and 60),
    alerts      integer not null check (alerts >= 0),
    muted       boolean not null default false,
    created_at  timestamptz not null default now(),
    primary key (user_id, player_id)
);
