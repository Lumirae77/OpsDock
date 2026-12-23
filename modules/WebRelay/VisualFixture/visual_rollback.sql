-- Isolated test rollback only. First disable visual feature and revoke visual sessions.
begin;
delete from opsdock_private.lease where capability='visual-window';
revoke execute on function opsdock_private.confirm_frame_delivery(uuid,uuid,uuid,text,text,text) from opsdock_backend;
drop function opsdock_private.confirm_frame_delivery(uuid,uuid,uuid,text,text,text);
revoke execute on function opsdock_private.device_arm_visual(text,bytea,text,bytea,bytea,boolean) from opsdock_backend;
drop function opsdock_private.device_arm_visual(text,bytea,text,bytea,bytea,boolean);
create or replace function opsdock_private.submit(p_owner uuid,p_session uuid,p_client uuid,p_lease text,p_id text,p_request jsonb)
returns text language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype; j opsdock_private.job%rowtype; d timestamptz:=pg_catalog.clock_timestamp(); o text; h bytea;
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'mcp') then return 'denied';end if;
 if jsonb_typeof(p_request) is distinct from 'object' or octet_length(p_request::text)>16384 or p_id is null or p_id !~ '^[0-9a-f]{64}$' then return 'malformed';end if;
 o:=p_request->>'op';h:=pg_catalog.sha256(pg_catalog.convert_to(p_request::text,'UTF8'));
 -- Backend additionally validates exact field/type schema. DB rejects scope escalation and frames.
 if o is null or o not in ('status','start','observe','point','action','report','stop','open_url') or
    p_request ?| array['scope','monitor','window','desktop','lease','epoch'] then return 'malformed';end if;
 select * into l from opsdock_private.lease where owner=p_owner and lease_id=p_lease for update;
 if not found or l.revoked or l.expires_at<=d then return 'revoked';end if;
 select * into j from opsdock_private.job where lease_id=p_lease and id=p_id;
 if found then
  if j.request_hash=h then return 'duplicate';else return 'malformed';end if;
 end if;
 -- Isolated launch-only prototype. Ordinary leases cannot launch; launch leases cannot observe/control windows.
 if l.capability='launch-only' then
   if o not in ('status','start','open_url','stop') then return 'denied';end if;
   if o='start' and l.launch_used then return 'denied';end if;
   if o='open_url' and (not l.launch_started or l.launch_used or
        (select count(*) from pg_catalog.jsonb_object_keys(p_request))<>2 or
        p_request->>'url' is distinct from l.launch_uri) then return 'denied';end if;
   if o<>'open_url' and (select count(*) from pg_catalog.jsonb_object_keys(p_request))<>1 then return 'malformed';end if;
 elsif o='open_url' then return 'denied';end if;
 -- Expired or uncertain ordinary operation invalidates the grant rather than retrying.
 if exists(select from opsdock_private.job where lease_id=p_lease and state in ('queued','taken','done') and expires_at<=d)
 and o<>'stop' then
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and state in ('queued','taken','done');
  return 'expired';
 end if;
 if exists(select from opsdock_private.job where lease_id=p_lease and op='stop' and state in ('queued','taken','done')) then return 'busy';end if;
 if o='stop' then
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and state in ('queued','taken','done');
 elsif l.submitted>=199 or exists(select from opsdock_private.job where lease_id=p_lease and state in ('queued','taken','done')) then return 'busy';
 end if;
 if l.submitted>=200 then return 'limit';end if;
 insert into opsdock_private.job values(p_lease,p_id,h,o,'queued',p_request,null,least(l.expires_at,d+interval '30 seconds'));
 update opsdock_private.lease set submitted=submitted+1,launch_used=launch_used or o='open_url' where lease_id=p_lease;
 return 'queued';
end $$;

create or replace function opsdock_private.complete(p_lease text,p_agent bytea,p_id text,p_response jsonb)
returns text language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;j opsdock_private.job%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp(); safe jsonb;
begin
 select * into l from opsdock_private.lease where lease_id=p_lease for update;
 if not found or l.agent_hash is distinct from p_agent or l.revoked or l.expires_at<=d then return 'revoked';end if;
 select native_client into c from opsdock_private.config where singleton;
 if not opsdock_private.session_active(l.owner,l.native_session,c,'native') then
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and state in ('queued','taken','done');
  return 'revoked';
 end if;
 select * into j from opsdock_private.job where lease_id=p_lease and id=p_id for update;
 if not found or j.state<>'taken' then return 'stale';end if;
 if j.expires_at<=d then
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and id=p_id;
  return 'expired';
 end if;
 if jsonb_typeof(p_response) is distinct from 'object' or octet_length(p_response::text)>262144 then return 'malformed';end if;
 safe:=p_response;
 if l.capability='launch-only' and j.op='start' and coalesce(p_response->'ok'='true'::jsonb,false) and p_response->>'status'='active' then
   update opsdock_private.lease set launch_started=true where lease_id=p_lease;
 end if;
 if j.op='open_url' then
   -- Never trust a claim that the page loaded; this tool only dispatches a typed URI.
   safe:=jsonb_build_object('ok',coalesce(p_response->'ok'='true'::jsonb,false) and coalesce(p_response->>'status'='launch_accepted',false),
      'status',case when p_response->'ok'='true'::jsonb and p_response->>'status'='launch_accepted' then 'launch_accepted'
                    when p_response->'ok'='false'::jsonb and p_response->>'status'='launch_refused' then 'launch_refused' else 'outcome_unknown' end,
      'retry',false,'loaded_verified',false);
 end if;
 if j.op='stop' then
  -- Always revoke on Stop outcome, but only report confirmed status from actual host.
  safe:=jsonb_build_object('ok',coalesce((p_response->'ok')='true'::jsonb,false) and coalesce(p_response->>'status'='stopped',false),
      'status',case when (p_response->'ok')='true'::jsonb and p_response->>'status'='stopped' then 'stopped' else 'stop_unconfirmed' end);
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
 end if;
 update opsdock_private.job set state='done',response=safe where lease_id=p_lease and id=p_id;
 return 'done';
end $$;

create or replace function opsdock_private.revoke_agent(p_lease text,p_agent bytea)
returns boolean language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;
begin
 select * into l from opsdock_private.lease where lease_id=p_lease for update;
 if not found or l.agent_hash is distinct from p_agent then return false;end if;
 update opsdock_private.lease set revoked=true where lease_id=p_lease;
 -- A confirmed Stop completion contains no private data and may be delivered.
 update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease
 and state in ('queued','taken','done') and not(op='stop' and state='done');
 return true;
end $$;

create or replace function opsdock_private.sweep()
returns void language plpgsql security definer set search_path='' as $$
begin
 -- Function may run manually / scheduled during service activity. No keepalive.
 delete from opsdock_private.pending_device where expires_at<=pg_catalog.now();
 delete from opsdock_private.rate_event where occurred_at<=pg_catalog.now()-interval '1 minute';
 delete from opsdock_private.device where expires_at<=pg_catalog.now();
 update opsdock_private.lease l set revoked=true where exists
   (select from opsdock_private.job j where j.lease_id=l.lease_id and j.state in ('queued','taken','done') and j.expires_at<=pg_catalog.now());
 update opsdock_private.job set state='cancelled',request=null,response=null where state in ('queued','taken','done') and expires_at<=pg_catalog.now();
 delete from opsdock_private.lease where expires_at<=pg_catalog.now();
 delete from opsdock_private.arm_nonce where expires_at<=pg_catalog.now();
end $$;
drop function opsdock_private.visual_coordinate_valid(jsonb,int,int,text);
alter table opsdock_private.job drop constraint job_op_check;
alter table opsdock_private.job add constraint job_op_check check(op in ('status','start','observe','point','action','report','stop','open_url'));
alter table opsdock_private.lease drop constraint visual_scope_check,drop constraint launch_capability_check;
alter table opsdock_private.lease add constraint launch_capability_check check((capability='window' and launch_uri is null and not launch_started and not launch_used) or (capability='launch-only' and launch_uri is not null and launch_uri in ('https://www.youtube.com/','https://music.yandex.ru/')));
alter table opsdock_private.lease drop column visual_coordinates,drop column visual_started,drop column frame_id,drop column frame_job_id,drop column frame_width,drop column frame_height,drop column frame_expires,drop column frame_delivered;
commit;
