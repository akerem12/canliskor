-- Going back to the server from before needs no change here: it doesn't look at these tables. Taking them away is
-- only for a database in which nobody has an account.
do $$
begin
    if exists (select 1 from users) then
        raise exception 'There are accounts; taking this migration back would delete them.' using errcode = 'restrict_violation';
    end if;
end
$$;

drop table data_imports, user_match_preferences, user_favorite_leagues, user_favorite_teams, auth_tokens, user_sessions, devices, user_preferences, users;
