-- PROPOSED migration; NOT APPLIED. Validate in isolated PostgreSQL first.
begin;
create schema opsdock_private;
revoke all on schema opsdock_private from public, anon, authenticated, service_role;
-- NOLOGIN capability only; an explicitly provisioned backend login gets this role.
create role opsdock_backend nologin noinherit;
grant usage on schema opsdock_private to opsdock_backend;
create table opsdock_private.config(
 singleton boolean primary key default true check(singleton),
 mcp_client uuid not null, native_client uuid not null check(native_client<>mcp_client)
);
-- Insert exact reviewed OAuth client UUIDs as separate admin configuration.
create table opsdock_private.device(
 owner uuid primary key,
 device_id text unique not null check(device_id ~ '^[0-9a-f]{64}$'),
 enrollment_session uuid not null,
 credential_hash bytea not null check(octet_length(credential_hash)=32),
 expires_at timestamptz not null,
 created_at timestamptz not null default now()
);
create table opsdock_private.pending_device(
 request_id text primary key check(request_id ~ '^[0-9a-f]{64}$'),
 poll_hash bytea not null check(octet_length(poll_hash)=32),
 code_hash bytea unique not null check(octet_length(code_hash)=32),
 owner uuid,
 enrollment_session uuid,
 next_poll timestamptz not null default now(),
 expires_at timestamptz not null
);
create index pending_expiry on opsdock_private.pending_device(expires_at);
create table opsdock_private.rate_event(
 rate_key bytea not null check(octet_length(rate_key)=32),
 occurred_at timestamptz not null default now()
);
create index rate_lookup on opsdock_private.rate_event(rate_key,occurred_at);
create table opsdock_private.lease(
 owner uuid primary key,
 lease_id text unique not null check(lease_id ~ '^[0-9a-f]{64}$'),
 native_session uuid not null,
 device_id text references opsdock_private.device(device_id) on delete cascade,
 arm_hash bytea not null check(octet_length(arm_hash)=32),
 agent_hash bytea not null check(octet_length(agent_hash)=32),
 expires_at timestamptz not null,
 revoked boolean not null default false,
 submitted int not null default 0 check(submitted between 0 and 200)
);
create table opsdock_private.arm_nonce(
 owner uuid not null, arm_hash bytea not null check(octet_length(arm_hash)=32),
 expires_at timestamptz not null,
 primary key(owner,arm_hash)
);
create index arm_expiry on opsdock_private.arm_nonce(expires_at);
create table opsdock_private.job(
 lease_id text not null references opsdock_private.lease(lease_id) on delete cascade,
 id text not null check(id ~ '^[0-9a-f]{64}$'),
 request_hash bytea not null check(octet_length(request_hash)=32),
 op text not null check(op in ('status','start','observe','point','action','report','stop')),
 state text not null check(state in ('queued','taken','done','delivered','cancelled')),
 request jsonb,
 response jsonb,
 expires_at timestamptz not null,
 primary key(lease_id,id),
 check(request is null or octet_length(request::text)<=16384),
 check(response is null or octet_length(response::text)<=262144)
);
create unique index job_one_active on opsdock_private.job(lease_id) where state in ('queued','taken','done');
create index job_expiry on opsdock_private.job(expires_at);
revoke all on all tables in schema opsdock_private from public,anon,authenticated,service_role,opsdock_backend;

-- Only trusted backend calls these functions after cryptographic JWT verification.
-- No data API exposure. Client never supplies subject except signed token validated by backend.
create function opsdock_private.session_active(p_owner uuid,p_session uuid,p_client uuid,p_role text)
returns boolean language sql stable security definer set search_path='' as $$
 select exists (
  select 1 from auth.sessions s
  join opsdock_private.config c on c.singleton
  join auth.oauth_clients oc on oc.id=s.oauth_client_id
  where s.id=p_session and s.user_id=p_owner and s.oauth_client_id=p_client
   and oc.deleted_at is null and (s.not_after is null or s.not_after>pg_catalog.now())
   and ((p_role='mcp' and p_client=c.mcp_client) or (p_role='native' and p_client=c.native_client))
 )
$$;
create function opsdock_private.open_lease(p_owner uuid,p_session uuid,p_client uuid,p_lease text,p_arm bytea,p_agent bytea,p_token_exp timestamptz,p_arm_exp timestamptz,p_device text)
returns boolean language plpgsql security definer set search_path='' as $$
declare d timestamptz:=pg_catalog.clock_timestamp();
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'native') or
   p_lease is null or p_lease !~ '^[0-9a-f]{64}$' or p_arm is null or p_agent is null or octet_length(p_arm)<>32 or octet_length(p_agent)<>32 or
   p_token_exp is null or p_token_exp<=d or p_token_exp>d+interval '1 hour' or p_arm_exp is null or p_arm_exp<p_token_exp or p_arm_exp>d+interval '30 days' then return false; end if;
 perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(p_owner::text,0));
 delete from opsdock_private.arm_nonce where owner=p_owner and expires_at<=d;
 if (select count(*) from opsdock_private.arm_nonce where owner=p_owner)>=1000 then return false; end if;
 insert into opsdock_private.arm_nonce values(p_owner,p_arm,p_arm_exp) on conflict do nothing;
 if not found then return false; end if;
 -- Old grant is removed atomically with all old work; new grant cannot see it.
 delete from opsdock_private.lease where owner=p_owner;
 insert into opsdock_private.lease(owner,lease_id,native_session,device_id,arm_hash,agent_hash,expires_at)
 values(p_owner,p_lease,p_session,p_device,p_arm,p_agent,least(p_token_exp,d+interval '10 minutes'));
 return true;
end $$;

create function opsdock_private.current_lease(p_owner uuid,p_session uuid,p_client uuid)
returns text language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;c uuid;
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'mcp') then return null;end if;
 select * into l from opsdock_private.lease where owner=p_owner for update;
 if not found or l.revoked or l.expires_at<=pg_catalog.now() then return null;end if;
 select native_client into c from opsdock_private.config where singleton;
 if not opsdock_private.session_active(l.owner,l.native_session,c,'native') then
  update opsdock_private.lease set revoked=true where lease_id=l.lease_id;
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=l.lease_id and state in ('queued','taken','done');
  return null;
 end if;
 return l.lease_id;
end $$;

create function opsdock_private.submit(p_owner uuid,p_session uuid,p_client uuid,p_lease text,p_id text,p_request jsonb)
returns text language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype; j opsdock_private.job%rowtype; d timestamptz:=pg_catalog.clock_timestamp(); o text; h bytea;
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'mcp') then return 'denied';end if;
 if jsonb_typeof(p_request) is distinct from 'object' or octet_length(p_request::text)>16384 or p_id is null or p_id !~ '^[0-9a-f]{64}$' then return 'malformed';end if;
 o:=p_request->>'op';h:=pg_catalog.sha256(pg_catalog.convert_to(p_request::text,'UTF8'));
 -- Backend additionally validates exact field/type schema. DB rejects scope escalation and frames.
 if o is null or o not in ('status','start','observe','point','action','report','stop') or
    p_request ?| array['scope','monitor','window','desktop','lease','epoch'] then return 'malformed';end if;
 select * into l from opsdock_private.lease where owner=p_owner and lease_id=p_lease for update;
 if not found or l.revoked or l.expires_at<=d then return 'revoked';end if;
 select * into j from opsdock_private.job where lease_id=p_lease and id=p_id;
 if found then
  if j.request_hash=h then return 'duplicate';else return 'malformed';end if;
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
 insert into opsdock_private.job values(p_lease,p_id,h,o,'queued',p_request,null,least(l.expires_at,d+interval '30 seconds'));
 update opsdock_private.lease set submitted=submitted+1 where lease_id=p_lease;
 return 'queued';
end $$;

create function opsdock_private.take(p_lease text,p_agent bytea)
returns jsonb language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;j opsdock_private.job%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp();
begin
 select * into l from opsdock_private.lease where lease_id=p_lease for update;
 if not found or l.agent_hash is distinct from p_agent or l.revoked or l.expires_at<=d then return jsonb_build_object('error','revoked');end if;
 select native_client into c from opsdock_private.config where singleton;
 if not opsdock_private.session_active(l.owner,l.native_session,c,'native') then
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and state in ('queued','taken','done');
  return jsonb_build_object('error','revoked');
 end if;
 select * into j from opsdock_private.job where lease_id=p_lease and state in ('queued','taken','done') for update;
 if not found then return jsonb_build_object('job',null);end if;
 if j.expires_at<=d then
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
  update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and id=j.id;
  return jsonb_build_object('error','expired');
 end if;
 if j.state<>'queued' then return jsonb_build_object('job',null);end if;
 update opsdock_private.job set state='taken',request=null where lease_id=p_lease and id=j.id;
 return jsonb_build_object('job',jsonb_build_object('id',j.id,'lease',p_lease,'state','taken','request',j.request));
end $$;

create function opsdock_private.complete(p_lease text,p_agent bytea,p_id text,p_response jsonb)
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
 if j.op='stop' then
  -- Always revoke on Stop outcome, but only report confirmed status from actual host.
  safe:=jsonb_build_object('ok',coalesce((p_response->'ok')='true'::jsonb,false) and coalesce(p_response->>'status'='stopped',false),
      'status',case when (p_response->'ok')='true'::jsonb and p_response->>'status'='stopped' then 'stopped' else 'stop_unconfirmed' end);
  update opsdock_private.lease set revoked=true where lease_id=p_lease;
 end if;
 update opsdock_private.job set state='done',response=safe where lease_id=p_lease and id=p_id;
 return 'done';
end $$;

create function opsdock_private.result(p_owner uuid,p_session uuid,p_client uuid,p_lease text,p_id text)
returns jsonb language plpgsql security definer set search_path='' as $$
declare l opsdock_private.lease%rowtype;j opsdock_private.job%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp();
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'mcp') then return jsonb_build_object('error','denied');end if;
 select * into l from opsdock_private.lease where owner=p_owner and lease_id=p_lease for update;
 if not found or l.expires_at<=d then return jsonb_build_object('error','revoked');end if;
 select * into j from opsdock_private.job where lease_id=p_lease and id=p_id for update;
 if not found or j.expires_at<=d or (l.revoked and j.op<>'stop') then return jsonb_build_object('error','revoked_or_expired');end if;
 if j.op<>'stop' then
  select native_client into c from opsdock_private.config where singleton;
  if not opsdock_private.session_active(l.owner,l.native_session,c,'native') then
    update opsdock_private.lease set revoked=true where lease_id=p_lease;
    update opsdock_private.job set state='cancelled',request=null,response=null where lease_id=p_lease and state in ('queued','taken','done');
    return jsonb_build_object('error','revoked');
  end if;
 end if;
 if j.state in ('queued','taken') then return jsonb_build_object('state','pending');end if;
 if j.state<>'done' then return jsonb_build_object('error','stale');end if;
 update opsdock_private.job set state='delivered',response=null where lease_id=p_lease and id=p_id;
 return jsonb_build_object('state','done','response',j.response);
end $$;

create function opsdock_private.revoke_agent(p_lease text,p_agent bytea)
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

-- Rate keys are server-derived hashes of trusted ingress address and account.
create function opsdock_private.allow_rate(p_key bytea,p_limit int)
returns boolean language plpgsql security definer set search_path='' as $$
begin
 if p_key is null or octet_length(p_key)<>32 or p_limit not between 1 and 20 then return false;end if;
 perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(pg_catalog.encode(p_key,'hex'),1));
 delete from opsdock_private.rate_event where rate_key=p_key and occurred_at<=pg_catalog.now()-interval '1 minute';
 if (select count(*) from opsdock_private.rate_event where rate_key=p_key)>=p_limit then return false;end if;
 insert into opsdock_private.rate_event(rate_key) values(p_key);
 return true;
end $$;

create function opsdock_private.device_begin(p_request text,p_poll bytea,p_code bytea,p_source bytea)
returns boolean language plpgsql security definer set search_path='' as $$
begin
 if p_request is null or p_request !~ '^[0-9a-f]{64}$' or p_poll is null or p_code is null or octet_length(p_poll)<>32 or octet_length(p_code)<>32 then return false;end if;
 if not opsdock_private.allow_rate(p_source,5) then return false;end if;
 -- Global bounded pending count under a lock, to avoid resource exhaustion.
 perform pg_catalog.pg_advisory_xact_lock(60112623);
 delete from opsdock_private.pending_device where expires_at<=pg_catalog.now();
 if (select count(*) from opsdock_private.pending_device)>=512 then return false;end if;
 insert into opsdock_private.pending_device(request_id,poll_hash,code_hash,expires_at)
 values(p_request,p_poll,p_code,pg_catalog.now()+interval '3 minutes') on conflict do nothing;
 return found;
end $$;

create function opsdock_private.device_claim(p_owner uuid,p_session uuid,p_client uuid,p_code bytea,p_source bytea)
returns boolean language plpgsql security definer set search_path='' as $$
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'native') or p_code is null or octet_length(p_code)<>32 then return false;end if;
 if not opsdock_private.allow_rate(p_source,8) then return false;end if;
 if not opsdock_private.allow_rate(pg_catalog.sha256(pg_catalog.convert_to('claim-sub:'||p_owner::text,'UTF8')),5) then return false;end if;
 update opsdock_private.pending_device set owner=p_owner,enrollment_session=p_session
 where code_hash=p_code and owner is null and expires_at>pg_catalog.now();
 return found;
end $$;

-- Poll secret proof is mandatory. Backend generates fresh random device token,
-- passes only hash here, returns plaintext to native process ONLY on 'paired'.
create function opsdock_private.device_poll(p_request text,p_poll bytea,p_device text,p_credential bytea)
returns text language plpgsql security definer set search_path='' as $$
declare p opsdock_private.pending_device%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp();
begin
 select * into p from opsdock_private.pending_device where request_id=p_request for update;
 if not found or p.poll_hash is distinct from p_poll or p.expires_at<=d then return 'denied';end if;
 if p.next_poll>d then return 'slow_down';end if;
 update opsdock_private.pending_device set next_poll=d+interval '2 seconds' where request_id=p_request;
 if p.owner is null then return 'authorization_pending';end if;
 select native_client into c from opsdock_private.config where singleton;
 if not opsdock_private.session_active(p.owner,p.enrollment_session,c,'native') then
  delete from opsdock_private.pending_device where request_id=p_request;return 'denied';
 end if;
 if p_device is null or p_device !~ '^[0-9a-f]{64}$' or p_credential is null or octet_length(p_credential)<>32 then return 'malformed';end if;
 -- Only one linked device per account for this initial product. Re-link
 -- replaces old credential and revokes existing lease by cascading delete.
 -- Lock owner before locking device on all device mutation paths.
 perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(p.owner::text,0));
 delete from opsdock_private.device where owner=p.owner;
 delete from opsdock_private.lease where owner=p.owner;
 insert into opsdock_private.device(owner,device_id,enrollment_session,credential_hash,expires_at)
 values(p.owner,p_device,p.enrollment_session,p_credential,d+interval '30 days');
 delete from opsdock_private.pending_device where request_id=p_request;
 return 'paired';
end $$;

create function opsdock_private.device_cancel(p_request text,p_poll bytea)
returns boolean language plpgsql security definer set search_path='' as $$
begin
 delete from opsdock_private.pending_device where request_id=p_request and poll_hash=p_poll;
 return found;
end $$;

-- No repeated browser token needed per arm: possession of linked device
-- credential + live provider enrollment session, exact fresh local arm nonce.
-- The local host MUST call only after explicit local scope arm.
create function opsdock_private.device_arm(p_device text,p_credential bytea,p_lease text,p_arm bytea,p_agent bytea)
returns boolean language plpgsql security definer set search_path='' as $$
declare owner_id uuid;v opsdock_private.device%rowtype;c uuid;d timestamptz:=pg_catalog.clock_timestamp();
begin
 select owner into owner_id from opsdock_private.device where device_id=p_device;
 if not found then return false;end if;
 perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(owner_id::text,0));
 select * into v from opsdock_private.device where owner=owner_id and device_id=p_device for update;
 if not found or v.credential_hash is distinct from p_credential or v.expires_at<=d then return false;end if;
 select native_client into c from opsdock_private.config where singleton;
 if not opsdock_private.session_active(v.owner,v.enrollment_session,c,'native') then
  delete from opsdock_private.device where device_id=p_device;return false;
 end if;
 if not opsdock_private.allow_rate(pg_catalog.sha256(pg_catalog.convert_to('arm:'||v.owner::text,'UTF8')),10) then return false;end if;
 return opsdock_private.open_lease(v.owner,v.enrollment_session,c,p_lease,p_arm,p_agent,least(v.expires_at,d+interval '10 minutes'),v.expires_at,v.device_id);
end $$;

create function opsdock_private.device_revoke(p_device text,p_credential bytea)
returns boolean language plpgsql security definer set search_path='' as $$
declare owner_id uuid;
begin
 select owner into owner_id from opsdock_private.device where device_id=p_device;
 if not found then return false;end if;
 perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(owner_id::text,0));
 delete from opsdock_private.device where owner=owner_id and device_id=p_device and credential_hash=p_credential;
 return found;
end $$;

create function opsdock_private.device_revoke_owner(p_owner uuid,p_session uuid,p_client uuid)
returns boolean language plpgsql security definer set search_path='' as $$
begin
 if not opsdock_private.session_active(p_owner,p_session,p_client,'native') then return false;end if;
 perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(p_owner::text,0));
 delete from opsdock_private.device where owner=p_owner;
 return found;
end $$;


create function opsdock_private.sweep()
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
revoke all on all functions in schema opsdock_private from public,anon,authenticated,service_role;
grant execute on function opsdock_private.session_active(uuid,uuid,uuid,text) to opsdock_backend;
-- open_lease is internal; device-bound wrapper is the only worker entry point.
grant execute on function opsdock_private.current_lease(uuid,uuid,uuid) to opsdock_backend;
grant execute on function opsdock_private.submit(uuid,uuid,uuid,text,text,jsonb) to opsdock_backend;
grant execute on function opsdock_private.take(text,bytea) to opsdock_backend;
grant execute on function opsdock_private.complete(text,bytea,text,jsonb) to opsdock_backend;
grant execute on function opsdock_private.result(uuid,uuid,uuid,text,text) to opsdock_backend;
grant execute on function opsdock_private.revoke_agent(text,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_begin(text,bytea,bytea,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_claim(uuid,uuid,uuid,bytea,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_poll(text,bytea,text,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_cancel(text,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_arm(text,bytea,text,bytea,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_revoke(text,bytea) to opsdock_backend;
grant execute on function opsdock_private.device_revoke_owner(uuid,uuid,uuid) to opsdock_backend;
grant execute on function opsdock_private.sweep() to opsdock_backend;
commit;
