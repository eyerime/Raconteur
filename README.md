# Raconteur

Blazor WebAssembly RSS reader and narrated story player with a dark, Spotify-inspired two-panel UI and Reddit palette (`#0B1416` canvas, `#131F23` surface, `#FF4500` accent).

## Features

- **RSS & Subreddit Channels**: Pre-wired with `r/nosleep`, `r/TIFU`, and `r/AmItheAsshole`, plus an RSS/Atom importer with live feed preview and duplicate/URL validation.
- **Two-Panel Responsive Reader**: Filterable (`All`, `Unplayed`, `Saved`) and searchable episode list paired with a customizable story reader (`14px–28px` font size, cross-channel bookmarking via episode snapshots, and truncated external source link). Fits `360px` mobile and `768px+` two-panel layouts without horizontal overflow.
- **Threaded Comments**: Sortable (`Top`, `New`, `OP only`), collapsible replies, OP/Update badges, "OP update" jump button, and click-to-narrate from any top-level comment.
- **Narrated Playback & Speech Highlighting**: Browser `speechSynthesis` narration with sentence chunking, live synchronized sentence highlighting (`HighlightedText`), play/pause, `±15s` seek, previous/next segment, queue reordering/removal, playback speed (`0.75x–2x`), curated voice picker, and Spotify-style volume/mute slider.
- **Optional Smart Mode & Post-Story Host (BYOK)**: Bring your own Google AI Studio (Gemini) API key (default `gemini-flash-lite-latest`, stored strictly in browser `localStorage` and sent directly via `x-goog-api-key`). While the story plays, Raconteur prefetches in the background without recapping the story — instead gathering what the comments suggested, reporting up-to-date details on the current state of the OP, and queuing the most relevant storytelling comments after the main post (`CommentsDigest` + AI picks), caching results per episode in the browser and falling back silently to deterministic non-AI host narration on any API/quota/safety error. Without a key, behavior is unchanged.
- **Hardened Supabase Backend**: Anonymous Auth (`auth.uid()` with RLS), persisted custom channels (`channels`), saved snapshots & listened flags (`episode_states` via atomic `security invoker` RPCs), user preferences (`user_settings`), and a hardened Deno Edge Function (`feed-proxy`).

## Architecture

- `Pages/Home.razor(.cs)`: Main two-panel workspace, `/c/{ChannelId}` routing, Smart mode settings modal, and cross-channel `Saved` episode playback/reading.
- `Components/`: UI components (`TopBar`, `EpisodeList`, `EpisodeRow`, `StoryReader`, `CommentList`, `HighlightedText`, `AudioPlayer`, `VolumeControl`, `QueuePanel`, `ImportDialog`, `SmartSettingsDialog`, `Modal`, `Toast`, etc.).
- `Services/`:
  - `PlayerQueueService` + `NarratorService` (`wwwroot/js/narrator.js`): speech queue (`Story`, `CommentsDigest`, `Comment`), sentence range highlighting, and Web Speech API interop.
  - `SmartSettingsService`, `GeminiClient`, `HostDigestService`: browser-only Gemini key/model storage, structured JSON comment/OP synthesis with `responseJsonSchema`, per-episode `localStorage` cache, and deterministic non-AI host fallback.
  - `Services/Supabase/*`: REST/Auth/RPC/Edge Function client (`SupabaseClient`) and domain services (`SupabaseChannelService`, `SupabaseFeedService`, `SupabaseCommentService`, `SupabaseEpisodeStateService`, `SupabaseSettingsService`).
  - `Services/Mock/*`: In-memory fallback used automatically in local dev when `Supabase` config is omitted.
- `supabase/`:
  - `migrations/`: Incremental SQL schema migrations with Row Level Security.
  - `functions/feed-proxy/index.ts`: Authenticated (`verify_jwt = true` + `role === "authenticated"` check), origin-restricted CORS, SSRF-hardened (IPv4/IPv6/CGNAT/mapped-IPv6 blocking, DNS A/AAAA resolution validation, max-3 manual redirect hops, `Content-Type` validation, 2 MB streaming body cap), TTL-cached (5–10 min), retry-backed (`429`/`5xx` exponential backoff) RSS/Atom/Reddit proxy with Reddit JSON/RSS fallbacks.

## Database ER Diagram

```mermaid
erDiagram
    AUTH_USERS {
        uuid id PK
    }
    CHANNELS {
        uuid user_id PK,FK
        text id PK
        text name
        text url
        timestamptz created_at
    }
    EPISODE_STATES {
        uuid user_id PK,FK
        text episode_id PK
        boolean is_saved
        boolean is_listened
        text channel_id
        text title
        text author
        text link
        integer minutes
        timestamptz updated_at
    }
    USER_SETTINGS {
        uuid user_id PK,FK
        double playback_speed
        double volume
        text voice
        text narrate_mode
        integer font_size
        timestamptz updated_at
    }

    AUTH_USERS ||--o{ CHANNELS : "owns (RLS auth.uid())"
    AUTH_USERS ||--o{ EPISODE_STATES : "tracks (RLS auth.uid())"
    AUTH_USERS ||--|| USER_SETTINGS : "configures (RLS auth.uid())"
    CHANNELS |o--o{ EPISODE_STATES : "optional channel_id snapshot"
```

## Rubric-to-Feature Mapping

| Rubric Area | Implementation | Key Files |
| --- | --- | --- |
| **Responsive Two-Panel UI** | Channel switcher, searchable/filterable list, story reader (`14px–28px`), collapsible threads, `360px` single-panel & `768px+` split view | [Home.razor](Pages/Home.razor), [EpisodeList.razor](Components/EpisodeList.razor), [StoryReader.razor](Components/StoryReader.razor), [AudioPlayer.razor](Components/AudioPlayer.razor) |
| **Web Speech Narration & UX** | Sentence-chunked `speechSynthesis`, live sentence highlighting, `±15s` seek, queue reorder/remove, speed, curated voices, volume/mute | [PlayerQueueService.cs](Services/PlayerQueueService.cs), [HighlightedText.razor](Components/HighlightedText.razor), [VolumeControl.razor](Components/VolumeControl.razor), [narrator.js](wwwroot/js/narrator.js) |
| **Smart Mode & Host Digest** | BYOK Gemini `localStorage` key + `x-goog-api-key` direct calls, structured JSON schema, episode cache, background prefetch, `CommentsDigest` (suggestions + OP state) + AI-picked comments, deterministic fallback | [SmartSettingsDialog.razor](Components/SmartSettingsDialog.razor), [SmartSettingsService.cs](Services/SmartSettingsService.cs), [GeminiClient.cs](Services/GeminiClient.cs), [HostDigestService.cs](Services/HostDigestService.cs) |
| **Relational Schema & RLS** | Per-user `channels`, `episode_states` (with cross-channel snapshot columns), `user_settings`, RLS policies, atomic `security invoker` RPCs | [20261207000001_init_raconteur.sql](supabase/migrations/20261207000001_init_raconteur.sql), [20261208000001_add_volume_to_settings.sql](supabase/migrations/20261208000001_add_volume_to_settings.sql), [20261208000002_episode_states_snapshot.sql](supabase/migrations/20261208000002_episode_states_snapshot.sql) |
| **Auth & Edge Function Security** | Anonymous Auth JWTs, `verify_jwt = true`, bare `anon` key rejection, Vercel + localhost CORS allowlist, DNS + IPv4/IPv6/CGNAT SSRF checks, manual redirects, 2 MB cap | [config.toml](supabase/config.toml), [index.ts](supabase/functions/feed-proxy/index.ts), [SupabaseClient.cs](Services/Supabase/SupabaseClient.cs) |
| **Feed Reliability & Fallbacks** | 5–10 min TTL cache, `429`/`5xx` exponential backoff retries, Arctic Shift + Reddit JSON/RSS fallbacks, friendly `ProxyError` messages | [index.ts](supabase/functions/feed-proxy/index.ts), [SupabaseFeedService.cs](Services/Supabase/SupabaseFeedService.cs), [SupabaseCommentService.cs](Services/Supabase/SupabaseCommentService.cs) |
| **Static Hosting & Build Hygiene** | Pinned Tailwind `v4.3.5`, fail-fast Vercel env check, SPA rewrites, `no-cache` `index.html`, immutable `_framework/**`, CSP `connect-src` & security headers, zero committed secrets | [vercel-build.sh](vercel-build.sh), [vercel.json](vercel.json), [.gitignore](.gitignore) |

## Local Development

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Tailwind CSS standalone CLI `v4.3.5`](https://github.com/tailwindlabs/tailwindcss/releases/tag/v4.3.5) placed at `tools/tailwindcss` (optional unless editing styles)

### Configuration

1. Copy the example config:
   ```bash
   cp wwwroot/appsettings.example.json wwwroot/appsettings.json
   ```
2. Set your Supabase project URL and publishable/anon key in `wwwroot/appsettings.json` (gitignored). If left unconfigured locally, Raconteur falls back to in-memory mock data.
3. Build CSS and run:
   ```bash
   ./tools/tailwindcss -i Styles/tailwind.css -o wwwroot/css/app.css --minify
   dotnet run
   ```

### Supabase Setup (Supabase CLI v3.x)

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

Raconteur publishes as a static Blazor WebAssembly bundle (`publish/wwwroot`) and includes [vercel.json](vercel.json) with SPA fallback rewrites, `no-cache` on `/index.html`, long-term `immutable` caching on `/_framework/*`, Content-Security-Policy (`connect-src` restricted to `'self'`, Supabase, and `https://generativelanguage.googleapis.com`), and security headers (`X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy`).

1. Import the GitHub repository into **Vercel**.
2. Set these **Environment Variables** in Vercel Project Settings:
   - `SUPABASE_URL` — your Supabase project URL (`https://<ref>.supabase.co`)
   - `SUPABASE_ANON_KEY` — your Supabase public/publishable key
3. Vercel automatically executes `vercel-build.sh`, which pins Tailwind CSS `v4.3.5`, installs .NET 10 if needed, fails fast if `SUPABASE_URL` or `SUPABASE_ANON_KEY` is missing on Vercel, writes `wwwroot/appsettings.json`, and runs:
   ```bash
   dotnet publish Raconteur.csproj -c Release -o publish
   ```
   and serves `publish/wwwroot`.

## Privacy

- **Without Smart mode**: No story or comment text is sent to any AI provider.
- **With Smart mode (BYOK)**: Your Google AI Studio API key is stored only in your browser's `localStorage`, never synced to Supabase, never sent to the `feed-proxy` Edge Function, and never placed in URLs. Requests go directly from your browser to Google's Generative Language API via the `x-goog-api-key` header.
- **Google data handling**: Story and comment text for the episodes you play is sent to Google using your own key; requests made on Google's free tier may be used by Google to improve its products.
