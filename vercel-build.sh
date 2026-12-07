#!/usr/bin/env bash
set -euo pipefail

# 1. Ensure Tailwind CSS v4 standalone CLI is available and build app.css
if [ ! -x "./tools/tailwindcss" ]; then
  mkdir -p ./tools
  curl -fsSL -o ./tools/tailwindcss \
    https://github.com/tailwindlabs/tailwindcss/releases/latest/download/tailwindcss-linux-x64
  chmod +x ./tools/tailwindcss
fi
./tools/tailwindcss -i Styles/tailwind.css -o wwwroot/css/app.css --minify

# 2. Ensure .NET 10 SDK is available (used on Vercel build containers)
if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -q "^10\."; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet"
  export PATH="$HOME/.dotnet:$PATH"
fi

# 3. Generate wwwroot/appsettings.json from environment variables when provided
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

# 4. Publish Blazor WebAssembly static bundle
dotnet publish Raconteur.csproj -c Release -o publish
