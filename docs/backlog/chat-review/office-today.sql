\pset footer off
with d as (select date_trunc('day', now() at time zone 'Africa/Cairo') at time zone 'Africa/Cairo' as day0)
select 'staff replies in Chatwoot today: '||count(*)||' (to '||count(distinct wa_id)||' clients)' from hazem.chatwoot_replies, d where created_at >= d.day0;
with d as (select date_trunc('day', now() at time zone 'Africa/Cairo') at time zone 'Africa/Cairo' as day0)
select 'tasks created today: '||count(*)||' | closed today (any): '||(select count(*) from hazem.staff_tasks, d where state='done' and updated_at >= d.day0)||' | open/overdue now: '||(select count(*) from hazem.staff_tasks where state in ('open','overdue')) from hazem.staff_tasks, d where created_at >= d.day0;
with d as (select date_trunc('day', now() at time zone 'Africa/Cairo') at time zone 'Africa/Cairo' as day0)
