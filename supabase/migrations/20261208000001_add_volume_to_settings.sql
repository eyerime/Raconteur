alter table public.user_settings
    add column if not exists volume double precision not null default 1.0
    check (volume >= 0.0 and volume <= 1.0);
