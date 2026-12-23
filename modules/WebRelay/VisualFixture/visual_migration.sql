-- Isolated v7 visual migration. Never apply to live database without separate review.
begin;
alter table opsdock_private.lease drop constraint launch_capability_check;
alter table opsdock_private.lease add column visual_coordinates boolean not null default false,
 add column visual_started boolean not null default false,
 add column frame_id text, add column frame_job_id text, add column frame_width int, add column frame_height int,
 add column frame_expires timestamptz, add column frame_delivered boolean not null default false,
 add constraint launch_capability_check check((capability in ('window','visual-window') and launch_uri is null and not launch_started and not launch_used) or
 (capability='launch-only' and launch_uri is not null and launch_uri in ('https://www.youtube.com/','https://music.yandex.ru/'))),
 add constraint visual_scope_check check((capability='visual-window' or (not visual_coordinates and not visual_started and frame_id is null)) and
 ((frame_id is null and frame_job_id is null and frame_width is null and frame_height is null and frame_expires is null and not frame_delivered) or
  (frame_id is not null and frame_job_id is not null and frame_width between 1 and 1280 and frame_height between 1 and 1280 and frame_expires is not null)));
alter table opsdock_private.job drop constraint job_op_check;
alter table opsdock_private.job add constraint job_op_check check(op in ('status','start','observe','point','action','report','stop','open_url','frame','coordinate'));
-- Trusted native device route only. Native UI must explicitly select ONE window and grant frame access;
-- coordinate_enabled is separate local consent. No HWND/window identity is sent to the relay.
create function opsdock_private.device_arm_visual(p_device text,p_credential bytea,p_lease text,p_arm bytea,p_agent bytea,p_coordinates boolean)
returns boolean language plpgsql security definer set search_path='' as $$
begin
 if p_coordinates is null then return false;end if;
 if not opsdock_private.device_arm(p_device,p_credential,p_lease,p_arm,p_agent) then return false;end if;
 update opsdock_private.lease set capability='visual-window',visual_coordinates=p_coordinates where lease_id=p_lease;
 return found;
end $$;
revoke all on function opsdock_private.device_arm_visual(text,bytea,text,bytea,bytea,boolean) from public,anon,authenticated,service_role;
grant execute on function opsdock_private.device_arm_visual(text,bytea,text,bytea,bytea,boolean) to opsdock_backend;
-- Validate pixel bounds before casts. Native remains final authority and rechecks frame hash/geometry/Stop.
create function opsdock_private.visual_coordinate_valid(r jsonb,w int,h int,f text)
returns boolean language plpgsql immutable set search_path='' as $$
declare k text; n int; x int; y int; tx int; ty int;
begin
 if jsonb_typeof(r) is distinct from 'object' or r->>'frame_id' is distinct from f or f is null or w is null or h is null then return false;end if;
 k:=r->>'kind'; select count(*) into n from pg_catalog.jsonb_object_keys(r);
 if jsonb_typeof(r->'x') is distinct from 'number' or jsonb_typeof(r->'y') is distinct from 'number' or
  coalesce(r->>'x','') !~ '^[0-9]{1,4}$' or coalesce(r->>'y','') !~ '^[0-9]{1,4}$' then return false;end if;
 x:=(r->>'x')::int;y:=(r->>'y')::int;
 if x<0 or y<0 or x>=w or y>=h then return false;end if;
 if k in ('click','double_click') then return n=5;end if;
 if k='scroll' then return n=6 and jsonb_typeof(r->'wheel')='number' and r->>'wheel' in ('-360','-240','-120','120','240','360');end if;
 if k='drag' then
  if n<>7 or jsonb_typeof(r->'to_x') is distinct from 'number' or jsonb_typeof(r->'to_y') is distinct from 'number' or
    coalesce(r->>'to_x','') !~ '^[0-9]{1,4}$' or coalesce(r->>'to_y','') !~ '^[0-9]{1,4}$' then return false;end if;
  tx:=(r->>'to_x')::int;ty:=(r->>'to_y')::int; return tx>=0 and ty>=0 and tx<w and ty<h;
 end if;
 return false;
end $$;
revoke all on function opsdock_private.visual_coordinate_valid(jsonb,int,int,text) from public,anon,authenticated,service_role,opsdock_backend;
-- Metadata-only witness becomes usable only after the waiting MCP invocation decrypts and validates the image.
create function opsdock_private.confirm_frame_delivery(p_owner uuid,p_session uuid,p_client uuid,p_lease text,p_id text,p_frame text)
returns boolean language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp();
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'mcp') then return false;end if;
 select * into l from opsdock_private.lease where owner=p_owner and lease_id=p_lease for update;
 if not found or l.revoked or l.expires_at<=d or l.capability<>'visual-window' or l.frame_expires<=d or l.frame_delivered or
    l.frame_id is distinct from p_frame or l.frame_job_id is distinct from p_id then return false;end if;
 select native_client into c from opsdock_private.config where singleton;
 if not opsdock_private.session_active(l.owner,l.native_session,c,'native') or not exists(select from opsdock_private.job where lease_id=p_lease and id=p_id and op='frame' and state='delivered' and response is null) then return false;end if;
 update opsdock_private.lease set frame_delivered=true where lease_id=p_lease;
 return true;
end $$;
revoke all on function opsdock_private.confirm_frame_delivery(uuid,uuid,uuid,text,text,text) from public,anon,authenticated,service_role;
grant execute on function opsdock_private.confirm_frame_delivery(uuid,uuid,uuid,text,text,text) to opsdock_backend;

create or replace function opsdock_private.submit(p_owner uuid,p_session uuid,p_client uuid,p_lease text,p_id text,p_request jsonb)
returns text language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype; j opsdock_private.job%rowtype; d timestamptz:=pg_catalog.clock_timestamp(); o text; h bytea;
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'mcp') then return 'denied';end if;
 if jsonb_typeof(p_request) is distinct from 'object' or octet_length(p_request::text)>16384 or p_id is null or p_id !~ '^[0-9a-f]{64}$' then return 'malformed';end if;
 o:=p_request->>'op';h:=pg_catalog.sha256(pg_catalog.convert_to(p_request::text,'UTF8'));
 -- Backend additionally validates exact field/type schema. DB rejects scope escalation and frames.
 if o is null or o not in ('status','start','observe','point','action','report','stop','open_url','frame','coordinate') or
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
 if o in ('frame','coordinate') then
  if l.capability<>'visual-window' or not l.visual_started then return 'denied';end if;
  if o='frame' then
   -- frame_key is generated by waiting relay invocation, never exposed in tool arguments.
   if (select count(*) from pg_catalog.jsonb_object_keys(p_request))<>2 or jsonb_typeof(p_request->'frame_key') is distinct from 'string' or
      length(coalesce(p_request->>'frame_key',''))<>392 or coalesce(p_request->>'frame_key','') !~ '^[A-Za-z0-9+/]+$' then return 'malformed';end if;
  else
   if not l.visual_coordinates or not l.frame_delivered or l.frame_expires<=d or
      not opsdock_private.visual_coordinate_valid(p_request,l.frame_width,l.frame_height,l.frame_id) then return 'denied';end if;
  end if;
 end if;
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
 insert into opsdock_private.job values(p_lease,p_id,h,o,'queued',p_request,null,least(l.expires_at,d+interval '30 seconds',case when o='coordinate' then l.frame_expires else l.expires_at end));
 if o in ('coordinate','frame','action','point','report','start','stop') and l.capability='visual-window' then
  update opsdock_private.lease set frame_id=null,frame_job_id=null,frame_width=null,frame_height=null,frame_expires=null,frame_delivered=false where lease_id=p_lease;
 end if;
 update opsdock_private.lease set submitted=submitted+1,launch_used=launch_used or o='open_url' where lease_id=p_lease;
 return 'queued';
end $$;

create or replace function opsdock_private.complete(p_lease text,p_agent bytea,p_id text,p_response jsonb)
returns text language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;j opsdock_private.job%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp(); safe jsonb; f jsonb; e jsonb; w int; h int; sw int; sh int; captured timestamptz;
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
 if l.capability='visual-window' and j.op='start' and coalesce(p_response->'ok'='true'::jsonb,false) and p_response->>'status'='active' then
  update opsdock_private.lease set visual_started=true where lease_id=p_lease;
 end if;
 if j.op='frame' then
  -- Only ciphertext is stored. The relay checks full encrypted shape before this call, and decrypts/authenticates after one-shot result delivery.
  safe:=jsonb_build_object('ok',false,'status','frame_rejected','retry',false);
  f:=p_response->'frame';e:=f->'encrypted';
  if l.capability='visual-window' and l.visual_started and p_response->'ok'='true'::jsonb and p_response->>'status'='frame' and
   (select count(*) from pg_catalog.jsonb_object_keys(p_response))=3 and jsonb_typeof(f)='object' and jsonb_typeof(e)='object' and
   (select count(*) from pg_catalog.jsonb_object_keys(case when jsonb_typeof(f)='object' then f else '{}'::jsonb end))=9 and (select count(*) from pg_catalog.jsonb_object_keys(case when jsonb_typeof(e)='object' then e else '{}'::jsonb end))=5 and
   f->>'frame_id' ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' and f->>'frame_id'<>'00000000-0000-0000-0000-000000000000' and
   f->>'mimeType'='image/png' and f->'expiresInSeconds'='15'::jsonb and e->>'alg'='RSA-OAEP-256+A256GCM' and
   length(e->>'key')=344 and e->>'key' ~ '^[A-Za-z0-9+/]+==$' and e->>'iv' ~ '^[A-Za-z0-9+/]{16}$' and e->>'tag' ~ '^[A-Za-z0-9+/]{22}==$' and
   length(e->>'data') between 4 and 245760 and e->>'data' ~ '^[A-Za-z0-9+/]+={0,2}$' and
   jsonb_typeof(f->'width')='number' and jsonb_typeof(f->'height')='number' and jsonb_typeof(f->'sourceWidth')='number' and jsonb_typeof(f->'sourceHeight')='number' and jsonb_typeof(f->'capturedAtUnixMs')='number' and
   f->>'width' ~ '^[0-9]{1,4}$' and f->>'height' ~ '^[0-9]{1,4}$' and f->>'sourceWidth' ~ '^[0-9]{1,8}$' and f->>'sourceHeight' ~ '^[0-9]{1,8}$' and f->>'capturedAtUnixMs' ~ '^[0-9]{13}$' then
    w:=(f->>'width')::int;h:=(f->>'height')::int;sw:=(f->>'sourceWidth')::int;sh:=(f->>'sourceHeight')::int;
    captured:=pg_catalog.to_timestamp((f->>'capturedAtUnixMs')::double precision/1000);
    if w between 1 and 1280 and h between 1 and 1280 and sw>=w and sh>=h and sw::bigint*sh<=16777216 and
       abs(w::bigint*sh-h::bigint*sw)<=greatest(sw,sh) and captured<=d+interval '2 seconds' and captured+interval '15 seconds'>d+interval '1 second' then
      safe:=p_response;
      update opsdock_private.lease set frame_id=f->>'frame_id',frame_job_id=p_id,frame_width=w,frame_height=h,
       frame_expires=least(l.expires_at,d+interval '15 seconds',captured+interval '15 seconds'),frame_delivered=false where lease_id=p_lease;
    end if;
   elsif p_response->'ok'='false'::jsonb then
    safe:=jsonb_build_object('ok',false,'status',case when p_response->>'status' in ('frame_disabled','frame_scope_too_large','frame_unavailable','frame_too_large','access_revoked','frame_interrupted','frame_failed','invalid_scope','remote_start_required','local_voice_only','busy','idle','revoked','expired','outcome_unknown','not_authorized') then p_response->>'status' else 'frame_rejected' end,'retry',false);
  end if;
 elsif p_response ? 'frame' or p_response->>'status'='frame' then
  safe:=jsonb_build_object('ok',false,'status','frame_rejected','retry',false);
 end if;
 if j.op='coordinate' then
   safe:=jsonb_build_object('ok',coalesce(p_response->'ok'='true'::jsonb,false) and coalesce(p_response->>'status'='dispatched_unverified',false),
   'status',case when p_response->'ok'='true'::jsonb and p_response->>'status'='dispatched_unverified' then 'dispatched_unverified' else 'outcome_unknown' end,'mustObserveAgain',true,'retry',false);
 end if;
 if j.op='stop' and l.capability='visual-window' then
   update opsdock_private.lease set frame_id=null,frame_job_id=null,frame_width=null,frame_height=null,frame_expires=null,frame_delivered=false where lease_id=p_lease;
 end if;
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
 update opsdock_private.lease set revoked=true,frame_id=null,frame_job_id=null,frame_width=null,frame_height=null,frame_expires=null,frame_delivered=false where lease_id=p_lease;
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
 update opsdock_private.lease set frame_id=null,frame_job_id=null,frame_width=null,frame_height=null,frame_expires=null,frame_delivered=false where frame_id is not null and (revoked or frame_expires<=pg_catalog.now());
 delete from opsdock_private.lease where expires_at<=pg_catalog.now();
 delete from opsdock_private.arm_nonce where expires_at<=pg_catalog.now();
end $$;
commit;
