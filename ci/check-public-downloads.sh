#!/usr/bin/env bash
# After a main release: fetch what installed copies fetch, signed out, from the public repository named in
# src/Omnishelf.Core/PublicRepo.cs (the app's single source for it). Fails if the rules bundle, its signature,
# either update feed or the privacy policy can't be downloaded anonymously. While the repository isn't
# public yet (GitHub answers 404 to anonymous requests) it only warns, so this job can land before the move.
set -euo pipefail

file=src/Omnishelf.Core/PublicRepo.cs
owner=$(sed -n 's/.*const string Owner = "\([A-Za-z0-9-]*\)";.*/\1/p' "$file")
name=$(sed -n 's/.*const string Name = "\([A-Za-z0-9._-]*\)";.*/\1/p' "$file")
if [[ -z "$owner" || -z "$name" ]]; then
  echo "::error::Couldn't read Owner and Name from $file"
  exit 1
fi
repo="https://github.com/$owner/$name"
echo "Public repository: $repo"

# No token, no cookies: exactly what a signed-out PC sees.
fetch() { curl --silent --show-error --location --max-redirs 3 --max-time 60 --output "$2" --write-out '%{http_code}' "$1" || true; }

tmp=$(mktemp -d)
# The repository page itself: a private or missing repository is a 404 to anyone signed out.
visible=$(curl --silent --output /dev/null --write-out '%{http_code}' --max-time 30 "$repo" || true)
if [[ "$visible" != "200" ]]; then
  echo "::warning::$repo isn't public yet (its page answered $visible signed out), so installed copies can't download updates or rules. Not failing until it is."
  exit 0
fi

failed=0
check() {
  local url=$1 out=$tmp/$2 min=$3 code size
  code=$(fetch "$url" "$out")
  size=$(stat -c %s "$out" 2>/dev/null || echo 0)
  if [[ "$code" != "200" || "$size" -lt "$min" ]]; then
    echo "::error::$url answered $code with $size bytes, signed out"
    failed=1
  else
    echo "ok  $url ($size bytes)"
  fi
}

check "$repo/releases/latest/download/omnishelf-rules.json" rules.json 2
check "$repo/releases/latest/download/omnishelf-rules.json.sig" rules.sig 64
check "$repo/releases/latest/download/releases.win-x64.json" feed-x64.json 2
check "$repo/releases/latest/download/releases.win-arm64.json" feed-arm64.json 2
check "https://raw.githubusercontent.com/$owner/$name/main/PRIVACY.md" privacy.md 200

sig=$(stat -c %s "$tmp/rules.sig" 2>/dev/null || echo 0)
if [[ "$sig" != "64" ]]; then
  echo "::error::The rules signature is $sig bytes, not 64"
  failed=1
fi

exit $failed
