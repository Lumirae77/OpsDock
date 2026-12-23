-- Requires exact V9 coordinate diagnostic migration; bounded frame refusal reasons only.
begin;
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
  safe:=jsonb_build_object('ok',false,'status','frame_rejected','retry',false,'reason','database_rejected');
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
       abs(w::bigint*sh-h::bigint*sw)<=greatest(sw,sh) then
     if captured>d+interval '2 seconds' or captured+interval '15 seconds'<=d+interval '1 second' then
      safe:=jsonb_build_object('ok',false,'status','frame_rejected','retry',false,'reason','frame_timestamp_invalid');
     else
      safe:=p_response;
      update opsdock_private.lease set frame_id=f->>'frame_id',frame_job_id=p_id,frame_width=w,frame_height=h,
       frame_expires=least(l.expires_at,d+interval '15 seconds',captured+interval '15 seconds'),frame_delivered=false where lease_id=p_lease;
     end if;
    end if;
   elsif p_response->'ok'='false'::jsonb then
    if p_response->>'status' in ('frame_disabled','frame_scope_too_large','frame_unavailable','frame_too_large','access_revoked','frame_interrupted','frame_failed','invalid_scope','remote_start_required','local_voice_only','busy','idle','revoked','expired','outcome_unknown','not_authorized','coordinate_scope_required','coordinate_unavailable','frame_expired','target_changed') then
     safe:=jsonb_build_object('ok',false,'status',p_response->>'status','retry',false);
    elsif p_response->>'status'='frame_rejected' and p_response->>'reason'='envelope_invalid' then
     safe:=jsonb_build_object('ok',false,'status','frame_rejected','reason','envelope_invalid','retry',false);
    end if;
  end if;
 elsif p_response ? 'frame' or p_response->>'status'='frame' then
  safe:=jsonb_build_object('ok',false,'status','frame_rejected','retry',false);
 end if;
 if j.op='coordinate' then
   -- The authenticated native agent may prove a refusal only before it attempted input.
   -- Receipt metadata is rebuilt, never forwarding arbitrary strings, title, screen, text or errors.
   if p_response->'ok'='false'::jsonb and p_response->>'status'='not_dispatched'
      and jsonb_typeof(p_response->'reason')='string'
      and p_response->>'reason' in ('frame_expired','frame_changed','scope_changed','target_unavailable','input_blocked','access_revoked','busy','invalid_request','unsupported_gesture')
      then
     safe:=jsonb_build_object('ok',false,'status','not_dispatched','reason',p_response->>'reason','mustObserveAgain',true,'retry',false);
   else
     safe:=jsonb_build_object('ok',coalesce(p_response->'ok'='true'::jsonb,false) and coalesce(p_response->>'status'='dispatched_unverified',false),
     'status',case when p_response->'ok'='true'::jsonb and p_response->>'status'='dispatched_unverified' then 'dispatched_unverified' else 'outcome_unknown' end,'mustObserveAgain',true,'retry',false);
   end if;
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
commit;
