#!/bin/bash
set -eu
cloud-init status --wait
release=__RELEASE__
mkdir -p /opt/deathwish/releases /var/lib/deathwish
id deathwish >/dev/null 2>&1 || useradd --system --no-create-home --shell /sbin/nologin deathwish
aws s3 cp s3://__BUCKET__/releases/$release.tar.gz /tmp/deathwish-$release.tar.gz --region __REGION__ --only-show-errors
trap 'rm -f -- "/tmp/deathwish-$release.tar.gz"' EXIT
echo '__SHA256__  /tmp/deathwish-__RELEASE__.tar.gz' | sha256sum -c -
mkdir -p /opt/deathwish/releases/$release
tar -xzf /tmp/deathwish-$release.tar.gz -C /opt/deathwish/releases/$release
chmod +x /opt/deathwish/releases/$release/DeathWish.Server
chown deathwish:deathwish /var/lib/deathwish
cat > /opt/deathwish/start.sh <<'START'
#!/bin/bash
set -eu
export SERVER_METRICS_PATH=/var/lib/deathwish/metrics-$(date -u +%Y%m%dT%H%M%S%N).csv
exec /opt/deathwish/current/DeathWish.Server 0.0.0.0 __PORT__
START
chmod +x /opt/deathwish/start.sh
cat > /etc/systemd/system/deathwish.service <<'UNIT'
[Unit]
Description=DeathWish test server
After=network-online.target
Wants=network-online.target
[Service]
User=deathwish
WorkingDirectory=/opt/deathwish/current
Environment=SERVER_ROOM_COUNT=__ROOMS__
Environment=SERVER_TICK_RATE=__TICK_RATE__
ExecStart=/opt/deathwish/start.sh
KillSignal=SIGINT
TimeoutStopSec=30
Restart=on-failure
RestartSec=5
NoNewPrivileges=true
[Install]
WantedBy=multi-user.target
UNIT
systemctl stop deathwish 2>/dev/null || true
ln -sfn /opt/deathwish/releases/$release /opt/deathwish/current
systemctl daemon-reload
systemctl enable --now deathwish
for attempt in $(seq 1 30); do
    if systemctl is-active --quiet deathwish && /bin/bash -c ': > /dev/tcp/127.0.0.1/__PORT__' 2>/dev/null; then
        echo "DeathWish release $release listening on __PORT__"
        exit 0
    fi
    sleep 1
done
journalctl -u deathwish -n 50 --no-pager
exit 1
