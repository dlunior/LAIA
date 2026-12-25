#!/usr/bin/env bash
# LAIA World — sets up the NUC as a LAIA Hub/World server (the same server image as the NAS).
# Run once on a fresh Ubuntu Server, as:
#   curl -fsSL https://raw.githubusercontent.com/dlunior/LAIA/main/docs/nuc-setup.sh | sudo bash
# Safe to run again: it only adds what's missing and brings the server up to date.
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then echo "Please run it with sudo (see the line at the top)."; exit 1; fi
say() { printf '\n\033[1;36m== %s\033[0m\n' "$1"; }

say "Time zone: New York (the nightly update times are local time)"
timedatectl set-timezone America/New_York || true

say "Installing Docker (from Docker's own site)"
if ! command -v docker >/dev/null 2>&1; then
  curl -fsSL https://get.docker.com | sh
fi
systemctl enable --now docker

say "Setting up LAIA in /opt/laia"
mkdir -p /opt/laia/data
cat > /opt/laia/docker-compose.yml <<'EOF'
# LAIA World on the NUC: the same image as the NAS (ghcr.io/dlunior/laia-server), run as World (LAIA_ROLE=world): the
# live sky pilots fly in; the NAS is the Hub and its backup. Host network so the Hub and LAIA Sim find it as "laia-nuc".
services:
  laia-server:
    image: ghcr.io/dlunior/laia-server:latest
    container_name: laia-server
    hostname: laia-nuc
    restart: unless-stopped
    network_mode: host
    volumes:
      - /opt/laia/data:/data
    environment:
      - TZ=America/New_York
      - LAIA_ROLE=world
EOF

say "LAIA updates: nightly after 4:30 AM, and when the Hub's 'Update all now' asks (restarts only on a new version)"
# LAIA writes its update helper into its data folder at every start; this runs it every 5 minutes.
rm -f /etc/cron.d/laia-update
echo "*/5 * * * * root [ -f /opt/laia/data/laia-host-update.sh ] && bash /opt/laia/data/laia-host-update.sh" > /etc/cron.d/laia-host-update
chmod 644 /etc/cron.d/laia-host-update
# By hand: sudo /opt/laia/update.sh updates at once.
cat > /opt/laia/update.sh <<'EOF'
#!/usr/bin/env bash
cd /opt/laia
docker compose pull -q
docker compose up -d
docker image prune -f >/dev/null
EOF
chmod +x /opt/laia/update.sh

say "Ubuntu's own security updates: automatic, restarting at 3:45 AM when one needs it"
apt-get install -y unattended-upgrades >/dev/null
cat > /etc/apt/apt.conf.d/52laia-auto-reboot <<'EOF'
Unattended-Upgrade::Automatic-Reboot "true";
Unattended-Upgrade::Automatic-Reboot-Time "03:45";
EOF

say "Starting LAIA"
cd /opt/laia
docker compose pull -q
docker compose up -d

say "Waiting for LAIA to answer"
for i in $(seq 1 60); do
  if out=$(curl -fsS http://127.0.0.1:47801/api/status 2>/dev/null); then
    ver=$(echo "$out" | sed -n 's/.*"version":"\([^"]*\)".*/\1/p')
    role=$(echo "$out" | sed -n 's/.*"role":"\([^"]*\)".*/\1/p')
    ip=$(hostname -I | awk '{print $1}')
    printf '\n\033[1;32mLAIA is running on the NUC: version %s, role %s.\033[0m\n' "$ver" "$role"
    echo "Control page: http://$ip:47801  (or http://laia-nuc:47801)"
    echo "LAIA Sim: Settings > Connection > Cloud, address $ip:47801"
    exit 0
  fi
  sleep 3
done
echo "LAIA didn't answer within 3 minutes. Send Claude the output of: sudo docker logs --tail 80 laia-server"
exit 1
