-- Accounts and what belongs to one. Only adds tables, so a version of the server from before runs on beside them.
-- Everything a person has hangs on users with "on delete cascade": deleting the account leaves nothing behind.

create table users (
    id                uuid primary key,
    email             text not null check (length(email) between 3 and 254),
    normalized_email  text not null unique check (length(normalized_email) between 3 and 254),
    -- Empty for somebody who only signs in with another service, once there is one.
    password_hash     text,
    -- Changes with the password and on "sign out everywhere"; sessions and links made under an older one are void.
    security_stamp    text not null,
    email_verified_at timestamptz,
    -- Counts the changes, so two at the same time can't overwrite each other.
    version           integer not null default 1,
    created_at        timestamptz not null default now(),
    updated_at        timestamptz not null default now()
);
-- For the clean-up of addresses nobody ever confirmed.
create index users_unverified_idx on users (created_at) where email_verified_at is null;

-- Null means never chosen, which is not the same as having chosen the default.
create table user_preferences (
    user_id    uuid primary key references users (id) on delete cascade,
    language   text check (language in ('tr', 'en')),
    theme      text check (theme in ('dark', 'light')),
    show_odds  boolean,
    version    integer not null default 1,
    updated_at timestamptz not null default now()
);

-- A browser or a phone. Without a user it is a visitor's who is notified but has no account.
create table devices (
    id           uuid primary key default gen_random_uuid(),
    user_id      uuid references users (id) on delete cascade,
    platform     text not null check (platform in ('web', 'android')),
    -- Such as "iPhone · Safari": enough to recognise one's own, and no more is kept.
    name         text check (length(name) <= 60),
    -- The hash of the secret the device itself holds. An id alone proves nothing.
    secret_hash  text,
    created_at   timestamptz not null default now(),
    last_seen_at timestamptz not null default now()
);
create index devices_user_id_idx on devices (user_id) where user_id is not null;
create index devices_last_seen_at_idx on devices (last_seen_at);

create table user_sessions (
    id             uuid primary key default gen_random_uuid(),
    user_id        uuid not null references users (id) on delete cascade,
    device_id      uuid not null references devices (id) on delete cascade,
    token_hash     text not null unique,
    csrf_token     text not null,
    security_stamp text not null,
    remembered     boolean not null,
    created_at     timestamptz not null default now(),
    last_seen_at   timestamptz not null default now(),
    expires_at     timestamptz not null,
    revoked_at     timestamptz
);
create index user_sessions_user_id_idx on user_sessions (user_id);
create index user_sessions_device_id_idx on user_sessions (device_id);
create index user_sessions_expires_at_idx on user_sessions (expires_at);

-- The links sent by e-mail. Only their hash is here.
create table auth_tokens (
    token_hash     text primary key,
    user_id        uuid not null references users (id) on delete cascade,
    purpose        text not null check (purpose in ('verify_email', 'reset_password')),
    security_stamp text not null,
    created_at     timestamptz not null default now(),
    expires_at     timestamptz not null,
    used_at        timestamptz
);
create index auth_tokens_user_id_idx on auth_tokens (user_id);
create index auth_tokens_expires_at_idx on auth_tokens (expires_at);

create table user_favorite_teams (
    user_id     uuid not null references users (id) on delete cascade,
    team_id     text not null check (team_id ~ '^[0-9]{1,15}$'),
    league_code text not null check (length(league_code) between 1 and 60),
    created_at  timestamptz not null default now(),
    primary key (user_id, team_id)
);

create table user_favorite_leagues (
    user_id     uuid not null references users (id) on delete cascade,
    league_code text not null check (length(league_code) between 1 and 60),
    created_at  timestamptz not null default now(),
    primary key (user_id, league_code)
);

create table user_match_preferences (
    user_id     uuid not null references users (id) on delete cascade,
    match_id    text not null check (match_id ~ '^[0-9]{1,15}$'),
    league_code text not null check (length(league_code) between 1 and 60),
    kickoff_at  timestamptz not null,
    preference  text not null check (preference in ('watch', 'mute')),
    updated_at  timestamptz not null default now(),
    primary key (user_id, match_id)
);
create index user_match_preferences_kickoff_at_idx on user_match_preferences (kickoff_at);

-- What was brought over from a browser, so the same transfer sent twice counts once.
create table data_imports (
    user_id      uuid not null references users (id) on delete cascade,
    import_id    uuid not null,
    payload_hash text not null,
    completed_at timestamptz not null default now(),
    result       jsonb not null,
    primary key (user_id, import_id)
);
