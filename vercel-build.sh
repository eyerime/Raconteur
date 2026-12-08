#!/usr/bin/env bash
set -euo pipefail

TAILWIND_VERSION="v4.3.5"

# 1. Ensure pinned Tailwind CSS v4 standalone CLI is available and build app.css
if [ ! -x "./tools/tailwindcss" ] || ! ./tools/tailwindcss --help 2>&1 | head -n 1 | grep -q "${TAILWIND_VERSION}"; then
  mkdir -p ./tools
  curl -fsSL -o ./tools/tailwindcss \
    "https://github.com/tailwindlabs/tailwindcss/releases/download/${TAILWIND_VERSION}/tailwindcss-linux-x64"
  chmod +x ./tools/tailwindcss
fi
./tools/tailwindcss -i Styles/tailwind.css -o wwwroot/css/app.css --minify

# 2. Ensure .NET 10 SDK is available (used on Vercel build containers)
if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -q "^10\."; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet"
  export PATH="$HOME/.dotnet:$PATH"
fi

# 3. Require Supabase env vars on Vercel builds so we never silently deploy mock data
if [ -n "${VERCEL:-}" ]; then
  if [ -z "${SUPABASE_URL:-}" ] || [ -z "${SUPABASE_ANON_KEY:-}" ]; then
    echo "ERROR: SUPABASE_URL and SUPABASE_ANON_KEY must be set when building on Vercel." >&2
    exit 1
  fi
fi

# 4. Generate wwwroot/appsettings.json from environment variables when provided
if [ -n "${SUPABASE_URL:-}" ] && [ -n "${SUPABASE_ANON_KEY:-}" ]; then
  cat > wwwroot/appsettings.json <<EOF
{
  "Supabase": {
    "Url": "${SUPABASE_URL}",
    "AnonKey": "${SUPABASE_ANON_KEY}"
  }
}
EOF
fi

# 5. Publish clean Blazor WebAssembly static bundle
rm -rf publish
dotnet publish Raconteur.csproj -c Release -o publish
