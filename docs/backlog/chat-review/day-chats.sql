\pset footer off
with test as (select trim(x) as wa from hazem.settings s, unnest(string_to_array(s.value, ',')) x where s.key = 'hazem.recipients'),
d as (select date_trunc('day', now() at time zone 'Africa/Cairo') at time zone 'Africa/Cairo' as day0),
ppl as (select p.id pid, p.wa_id, min(t.created_at) first_at, row_number() over (order by min(t.created_at)) ord
  from hazem.turns t join hazem.persons p on p.wa_id=t.wa_id, d
  where t.created_at >= d.day0 and t.wa_id not in (select wa from test) and t.wa_id not like '2010000000%'
  group by p.id, p.wa_id),
rows as (
  select k.ord, k.pid, k.wa_id, t.created_at, t.turn_id,
    (select string_agg(case m->>'type'
        when 'text' then m->>'text'
        when 'interactive' then '[زرار: '||coalesce(m->'interactive'->>'title', (m->'interactive')::text)||']'||coalesce(' + '||nullif(m->>'text',''),'')
        when 'image' then '[صورة]'||coalesce(' '||nullif(m->>'caption',''),'')
        when 'audio' then '[صوت] '||coalesce('«'||nullif(m->>'transcript','')||'»','(من غير تفريغ)')
        when 'reaction' then '[رياكشن]'
        else '['||coalesce(m->>'type','?')||' '||coalesce(m->>'original_type','')||']' end, ' ⏎ ') from jsonb_array_elements(t.messages) m) as inn,
    (select string_agg(left(coalesce(a->>'text',''),300)||coalesce(' {'||(select string_agg(coalesce(c->>'title',(c)::text),' / ') from jsonb_array_elements(case jsonb_typeof(a->'interactive'->'choices') when 'array' then a->'interactive'->'choices' else '[]'::jsonb end) c)||'}',''), ' ‖ ') from jsonb_array_elements(t.actions) a) as outt,
    (select c.intent||'/'||c.confidence||coalesce(' mode='||nullif(c.consultation_mode,'unknown'),'')||coalesce(' svc='||c.service,'')||coalesce(' matter='||c.matter_type,'') from hazem.classifications c where c.turn_id=t.turn_id order by c.created_at desc limit 1) as cls,
    (select string_agg(r.text_key, ',') from hazem.turn_replies r where r.turn_id=t.turn_id) as keys,
    (select string_agg(g.purpose||':'||g.guard, ',') from hazem.generated_replies g where g.turn_id=t.turn_id) as written
  from ppl k join hazem.turns t on t.wa_id=k.wa_id, d
  where t.created_at >= d.day0 - interval '1 day')
select case when lag(ord) over (order by ord, created_at) is distinct from ord then
   E'\n######## T'||ord||' '||left(wa_id,4)||'******'||right(wa_id,2)||' | office: replies='||coalesce((select count(*)::text||' last '||to_char(max(r.created_at) at time zone 'Africa/Cairo','MM-DD HH24:MI') from hazem.chatwoot_replies r where r.wa_id=rows.wa_id having count(*)>0),'0')
   ||' | tasks='||coalesce((select string_agg(st.type||'/'||st.state||'@'||to_char(st.created_at at time zone 'Africa/Cairo','MM-DD HH24:MI'), ',') from hazem.staff_tasks st where st.person_id=rows.pid),'-')
   ||' | appts='||coalesce((select string_agg(a.service||'@'||to_char(a.starts_at at time zone 'Africa/Cairo','MM-DD HH24:MI')||'='||a.state, ',') from hazem.appointments a where a.person_id=rows.pid),'-')||E'\n' else '' end
  || to_char(created_at at time zone 'Africa/Cairo','MM-DD HH24:MI')||' IN: '||coalesce(left(inn,420),'-')||E'\n   OUT: '||coalesce(outt,'(no reply)')||E'\n   AI: '||coalesce(cls,'-')||' | '||coalesce(keys,'-')||coalesce(' | w='||written,'')
from rows order by ord, created_at;
select E'\n== now (Cairo): '||to_char(now() at time zone 'Africa/Cairo','YYYY-MM-DD HH24:MI');
