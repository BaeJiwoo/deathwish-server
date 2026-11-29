#!/bin/bash
set -eu
export LC_ALL=C
first='__FIRST__'
last='__LAST__'
results=$(mktemp -d)
trap 'rm -rf -- "$results"' EXIT
mkdir "$results/metrics"
if [ -n "$first" ]; then
    # Journal bounds are expressed in Unix seconds. Metrics retain their full UTC precision.
    journalctl -u deathwish --no-pager --since "@$(date -d "$first" +%s)" \
        --until "@$(($(date -d "$last" +%s) + 1))" > "$results/server.log"
else
    journalctl -u deathwish --no-pager > "$results/server.log"
fi
cp /opt/deathwish/current/build.json "$results/build.json"
for source in /var/lib/deathwish/*.csv; do
    [ -f "$source" ] || continue
    dest="$results/metrics/${source##*/}"
    if [ -z "$first" ]; then
        cp -- "$source" "$dest"
    else
        # Server timestamps use the same fixed-width UTC .NET round-trip format as the bounds.
        awk -F, -v first="$first" -v last="$last" 'NR==1 { header=$0; cols=NF; next }
            NF==cols && $1>=first && $1<=last { if (!seen++) print header; print }' "$source" > "$dest"
        if [ ! -s "$dest" ]; then rm -- "$dest"; fi
    fi
done
aws s3 cp "$results/" s3://__BUCKET__/results/__RUN__/ --region __REGION__ --recursive --only-show-errors
