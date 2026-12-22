-- Separate proposed migration, after queue schema; NOT APPLIED.
-- Configure only after exact reviewed OAuth client IDs are inserted by admin.
begin;
create function opsdock_private.custom_access_token_hook(event jsonb)
returns jsonb language plpgsql stable security invoker set search_path='' as $$
declare claims jsonb:=event->'claims'; c opsdock_private.config%rowtype;
begin
 select * into c from opsdock_private.config where singleton;
 if not found or jsonb_typeof(claims) is distinct from 'object' then return event;end if;
 if event->>'client_id'=c.mcp_client::text then
  claims:=jsonb_set(claims,'{aud}',to_jsonb('https://opsdock-example.invalid/mcp'::text));
 elsif event->>'client_id'=c.native_client::text then
  claims:=jsonb_set(claims,'{aud}',to_jsonb('https://opsdock-example.invalid/enroll'::text));
 end if;
 return jsonb_set(event,'{claims}',claims);
end $$;
revoke all on function opsdock_private.custom_access_token_hook(jsonb) from public,anon,authenticated,service_role,opsdock_backend;
grant usage on schema opsdock_private to supabase_auth_admin;
grant select on opsdock_private.config to supabase_auth_admin;
grant execute on function opsdock_private.custom_access_token_hook(jsonb) to supabase_auth_admin;
commit;
