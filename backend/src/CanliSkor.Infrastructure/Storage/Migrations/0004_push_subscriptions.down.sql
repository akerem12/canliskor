-- Same as 0003: an older server doesn't need this. Whoever subscribed since is only in here, and only the server can
-- read the addresses, so nothing is thrown away as long as there is somebody.
do $$
begin
    if exists (select 1 from push_subscriptions) then
        raise exception 'There are subscriptions; taking this migration back would delete them.' using errcode = 'restrict_violation';
    end if;
end
$$;

drop table push_subscriptions;
