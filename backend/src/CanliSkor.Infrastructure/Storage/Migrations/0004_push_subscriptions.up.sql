-- Where notifications are sent, encrypted. push_subscribers stays as it is: the server copies its rows over (it has the
-- key, this file doesn't) and an older version of the server can still use them. Dropping it is a later migration's.

create table push_subscriptions (
    id                 uuid primary key default gen_random_uuid(),
    -- One device is reached in one way.
    device_id          uuid not null unique references devices (id) on delete cascade,
    channel            text not null,
    -- SHA-256 of the address, to find it by and to keep it unique. The address is random and long: nothing to guess.
    endpoint_hash      text not null unique,
    encrypted_endpoint text not null,
    -- The browser's two keys, together. Empty for a phone.
    encrypted_keys     text,
    language           text not null,
    team_ids           text[] not null,
    match_ids          text[] not null,
    muted_match_ids    text[] not null,
    kickoff_reminder   boolean not null,
    lineup_alerts      boolean not null,
    -- The id the browser made up for itself: a label, proof of nothing.
    label              text,
    updated_at         timestamptz not null default now()
);
