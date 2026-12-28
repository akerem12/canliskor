-- Going back to the server from before doesn't need this. An account's players are nowhere else, so nothing is thrown
-- away as long as there are any. What a visitor's device follows is in its browser too, which sends it again on the
-- next visit.
do $$
begin
    if exists (select 1 from user_favorite_players) then
        raise exception 'There are accounts that follow players; taking this migration back would delete that.' using errcode = 'restrict_violation';
    end if;
end
$$;

drop table user_favorite_players;
alter table push_subscriptions drop column if exists player_alerts;
alter table push_subscribers drop column if exists player_alerts;
