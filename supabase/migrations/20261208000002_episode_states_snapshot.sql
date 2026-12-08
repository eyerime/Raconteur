-- Segment 4: add channel_id and episode snapshot columns to episode_states for cross-channel Saved.

alter table public.episode_states
    add column if not exists channel_id text,
    add column if not exists title text,
    add column if not exists author text,
    add column if not exists link text,
    add column if not exists minutes integer;

create index if not exists idx_episode_states_user_saved
    on public.episode_states (user_id, updated_at desc)
    where is_saved = true;

drop function if exists public.set_episode_saved(text, boolean);

create or replace function public.set_episode_saved(
    p_episode_id text,
    p_saved boolean,
    p_channel_id text default null,
    p_title text default null,
    p_author text default null,
    p_link text default null,
    p_minutes integer default null
)
returns void
language plpgsql
security invoker
set search_path = public
as $$
begin
    if auth.uid() is null then
        raise exception 'Not authenticated';
    end if;

    insert into public.episode_states (
        user_id, episode_id, is_saved, channel_id, title, author, link, minutes, updated_at
    )
    values (
        auth.uid(), p_episode_id, p_saved, p_channel_id, p_title, p_author, p_link, p_minutes, now()
    )
    on conflict (user_id, episode_id)
    do update set
        is_saved = excluded.is_saved,
        channel_id = coalesce(excluded.channel_id, public.episode_states.channel_id),
        title = coalesce(excluded.title, public.episode_states.title),
        author = coalesce(excluded.author, public.episode_states.author),
        link = coalesce(excluded.link, public.episode_states.link),
        minutes = coalesce(excluded.minutes, public.episode_states.minutes),
        updated_at = now();
end;
$$;

grant execute on function public.set_episode_saved(text, boolean, text, text, text, text, integer) to authenticated;
