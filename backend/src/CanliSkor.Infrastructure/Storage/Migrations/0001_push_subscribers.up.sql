-- The table as it has been in use since October 2026, so this changes nothing where it exists already.
-- There is no way down: it would drop the subscribers.
create table if not exists push_subscribers (
    endpoint          text primary key,
    p256dh            text not null,
    auth              text not null,
    language          text not null,
    team_ids          text[] not null,
    match_ids         text[] not null,
    kickoff_reminder  boolean not null,
    lineup_alerts     boolean not null,
    updated_at        timestamptz not null default now(),
    channel           text not null default 'Web',
    device_id         text,
    muted_match_ids   text[] not null default '{}'
);
alter table push_subscribers add column if not exists channel text not null default 'Web';
alter table push_subscribers add column if not exists device_id text;
alter table push_subscribers add column if not exists muted_match_ids text[] not null default '{}';
