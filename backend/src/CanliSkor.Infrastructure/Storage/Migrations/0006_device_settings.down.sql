-- Going back to the server from before doesn't need this. Nothing is lost for good: every device has its settings itself
-- and sends them again on the next visit.
alter table push_subscriptions drop column if exists quiet_from, drop column if exists quiet_to, drop column if exists hide_scores;
alter table push_subscribers drop column if exists quiet_from, drop column if exists quiet_to, drop column if exists hide_scores;
