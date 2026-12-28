-- How a device wants its notifications, whoever is signed in on it: the hours it isn't to be disturbed in (Istanbul's
-- clock, 0 to 23, neither or both), and whether they may say how a match stands. Only adds: existing rows keep
-- everything, and the version before this one keeps working on the tables (it leaves the columns alone).
alter table push_subscribers
    add column if not exists quiet_from smallint check (quiet_from between 0 and 23),
    add column if not exists quiet_to smallint check (quiet_to between 0 and 23),
    add column if not exists hide_scores boolean not null default false;
alter table push_subscriptions
    add column if not exists quiet_from smallint check (quiet_from between 0 and 23),
    add column if not exists quiet_to smallint check (quiet_to between 0 and 23),
    add column if not exists hide_scores boolean not null default false;
