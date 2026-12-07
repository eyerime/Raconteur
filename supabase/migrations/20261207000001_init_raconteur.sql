-- Segment 3 schema: user channels, per-user episode states, and user settings.

create table if not exists public.channels (
    id text not null,
    user_id uuid not null default auth.uid() references auth.users(id) on delete cascade,
    name text not null,
    url text not null,
    created_at timestamptz not null default now(),
    primary key (user_id, id)
);

alter table public.channels enable row level security;

drop policy if exists "Users manage own channels" on public.channels;
create policy "Users manage own channels"
    on public.channels
    for all
    to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

create table if not exists public.episode_states (
    user_id uuid not null default auth.uid() references auth.users(id) on delete cascade,
    episode_id text not null,
    is_saved boolean not null default false,
    is_listened boolean not null default false,
    updated_at timestamptz not null default now(),
    primary key (user_id, episode_id)
);

alter table public.episode_states enable row level security;

drop policy if exists "Users manage own episode states" on public.episode_states;
create policy "Users manage own episode states"
    on public.episode_states
    for all
    to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

create table if not exists public.user_settings (
    user_id uuid primary key default auth.uid() references auth.users(id) on delete cascade,
    playback_speed double precision not null default 1.0,
    voice text not null default '',
    narrate_mode text not null default 'Off' check (narrate_mode in ('Off', 'Top5', 'Top10')),
    font_size integer not null default 18 check (font_size between 14 and 28),
    updated_at timestamptz not null default now()
);

alter table public.user_settings enable row level security;

drop policy if exists "Users manage own settings" on public.user_settings;
create policy "Users manage own settings"
    on public.user_settings
    for all
    to authenticated
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

-- Atomic episode state helpers so updating saved does not overwrite listened and vice versa.
create or replace function public.set_episode_saved(p_episode_id text, p_saved boolean)
returns void
language plpgsql
security invoker
set search_path = public
as $$
begin
    if auth.uid() is null then
        raise exception 'Not authenticated';
    end if;

    insert into public.episode_states (user_id, episode_id, is_saved, updated_at)
    values (auth.uid(), p_episode_id, p_saved, now())
    on conflict (user_id, episode_id)
    do update set
        is_saved = excluded.is_saved,
        updated_at = now();
end;
$$;

create or replace function public.set_episode_listened(p_episode_id text)
returns void
language plpgsql
security invoker
set search_path = public
as $$
begin
    if auth.uid() is null then
        raise exception 'Not authenticated';
    end if;

    insert into public.episode_states (user_id, episode_id, is_listened, updated_at)
    values (auth.uid(), p_episode_id, true, now())
    on conflict (user_id, episode_id)
    do update set
        is_listened = true,
        updated_at = now();
end;
$$;

grant execute on function public.set_episode_saved(text, boolean) to authenticated;
grant execute on function public.set_episode_listened(text) to authenticated;
