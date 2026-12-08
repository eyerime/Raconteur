# Raconteur

Blazor WebAssembly RSS reader and narrated story player with a dark, Spotify-inspired two-panel UI and Reddit palette (`#0B1416` canvas, `#131F23` surface, `#FF4500` accent).

## Features

- **RSS & Subreddit Channels**: Pre-wired with `r/nosleep`, `r/TIFU`, and `r/AmItheAsshole`, plus an RSS/Atom importer with live feed preview and duplicate/URL validation.
- **Two-Panel Reader**: Filterable (`All`, `Unplayed`, `Saved`) and searchable episode list paired with a customizable story reader (`14px–28px` font size, save/bookmark, and external source link).
- **Threaded Comments**: Sortable (`Top`, `New`, `OP only`), collapsible replies, OP/Update badges, "OP update" jump button, and click-to-narrate from any top-level comment.
- **Narrated Playback & Queue**: Browser `speechSynthesis` narration with sentence chunking, play/pause, `±15s` seek, previous/next segment, queue reordering/removal, playback speed (`0.75x–2x`), curated voice picker, and Spotify-style volume/mute slider.
- **Supabase Persistence**: Anonymous Auth (`auth.uid()` with RLS), persisted custom channels (`channels`), saved/listened flags (`episode_states` via atomic RPCs), user preferences (`user_settings`), and a Deno Edge Function (`feed-proxy`) for CORS-free RSS/Atom and Reddit fetching.

## Architecture

- `Pages/Home.razor(.cs)`: Main two-panel workspace and `/c/{ChannelId}` routing.
- `Components/`: UI components (`TopBar`, `EpisodeList`, `StoryReader`, `CommentList`, `AudioPlayer`, `VolumeControl`, `QueuePanel`, `ImportDialog`, `Modal`, `Toast`, etc.).
- `Services/`:
  - `PlayerQueueService` + `NarratorService` (`wwwroot/js/narrator.js`): speech queue & Web Speech API interop.
  - `Services/Supabase/*`: REST/Auth/RPC/Edge Function client (`SupabaseClient`) and domain services (`SupabaseChannelService`, `SupabaseFeedService`, `SupabaseCommentService`, `SupabaseEpisodeStateService`, `SupabaseSettingsService`).
  - `Services/Mock/*`: In-memory fallback used automatically when `Supabase` config is omitted.
- `supabase/`: SQL migrations (`supabase/migrations/`) and `feed-proxy` Edge Function (`supabase/functions/feed-proxy/index.ts`).

## Local Development

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Tailwind CSS standalone CLI](https://github.com/tailwindlabs/tailwindcss/releases) placed at `tools/tailwindcss` (optional unless editing styles)

### Configuration

1. Copy the example config:
   ```bash
   cp wwwroot/appsettings.example.json wwwroot/appsettings.json
   ```
2. Set your Supabase project URL and publishable/anon key in `wwwroot/appsettings.json` (gitignored). If left unconfigured, Raconteur falls back to in-memory mock data.
3. Build CSS and run:
   ```bash
   ./tools/tailwindcss -i Styles/tailwind.css -o wwwroot/css/app.css --minify
   dotnet run
   ```

### Supabase Setup

1. Enable **Anonymous Sign-Ins** in **Authentication → Providers**.
2. Push migrations (`supabase/migrations/`):
   ```bash
   npx supabase link --project-ref <PROJECT_REF>
   npx supabase db push --remote
   ```
3. Deploy the RSS proxy Edge Function (with `verify_jwt = true` in `supabase/config.toml`):
   ```bash
   npx supabase functions deploy feed-proxy --use-api
   ```

## Production Build & Vercel Deployment

Raconteur publishes as a static Blazor WebAssembly bundle (`publish/wwwroot`) and includes [vercel.json](vercel.json) with SPA fallback rewrites so deep links like `/c/nosleep` load cleanly on refresh.

1. Import the GitHub repository into **Vercel**.
2. Set these **Environment Variables** in Vercel Project Settings:
   - `SUPABASE_URL` — your Supabase project URL (`https://<ref>.supabase.co`)
   - `SUPABASE_ANON_KEY` — your Supabase public/publishable key
3. Vercel automatically executes `vercel-build.sh`, which builds Tailwind CSS, installs .NET 10 if needed, writes `wwwroot/appsettings.json` from the environment variables, and runs:
   ```bash
   dotnet publish Raconteur.csproj -c Release -o publish
   ```
   and serves `publish/wwwroot`.
