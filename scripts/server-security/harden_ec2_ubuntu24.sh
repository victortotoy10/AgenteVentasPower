#!/usr/bin/env bash
# Script de endurecimiento base idempotente para AWS EC2 Ubuntu 24.04 LTS
# Aplica: SSH hardening (drop-in), UFW, unattended-upgrades y fail2ban (backend=systemd).
# NO modifica nginx ni agenteventas.service automaticamente para no interrumpir produccion sin revisar.
#
# Uso: sudo bash harden_ec2_ubuntu24.sh

set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
    echo "Error: ejecuta este script con sudo: sudo bash $0" >&2
    exit 1
fi

TARGET_USER="${SUDO_USER:-ubuntu}"
USER_HOME=$(getent passwd "$TARGET_USER" | cut -d: -f6 || true)

echo "=== [1/5] Verificacion de llaves SSH antes de desactivar contrasenas ==="
if [ -z "$USER_HOME" ] || [ ! -s "$USER_HOME/.ssh/authorized_keys" ]; then
    echo "ABORTADO: No se encontro $USER_HOME/.ssh/authorized_keys con llaves validas." >&2
    echo "Agrega tu llave publica antes de ejecutar este script para evitar quedarte fuera del servidor." >&2
    exit 1
fi
echo "OK: Se detectaron llaves en $USER_HOME/.ssh/authorized_keys."

echo "=== [2/5] Configurando SSH hardening en /etc/ssh/sshd_config.d/00-hardening.conf ==="
cat > /etc/ssh/sshd_config.d/00-hardening.conf <<'EOF'
# Hardening aplicado para Ubuntu 24.04 EC2 (prioridad alta sobre 50-cloud-init.conf)
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
ChallengeResponseAuthentication no
PubkeyAuthentication yes
X11Forwarding no
MaxAuthTries 3
LoginGraceTime 30
EOF
chmod 644 /etc/ssh/sshd_config.d/00-hardening.conf

sshd -t
echo "Validacion sshd -t OK. Configuracion efectiva:"
sshd -T | grep -E '^(permitrootlogin|passwordauthentication|kbdinteractiveauthentication|pubkeyauthentication) '
systemctl reload ssh
echo "Servicio SSH recargado. IMPORTANTE: prueba abrir otra terminal SSH antes de cerrar esta."

echo "=== [3/5] Configurando UFW ==="
if ! command -v ufw >/dev/null 2>&1; then
    apt-get update -qq && apt-get install -y -qq ufw
fi
ufw allow OpenSSH
if nginx -v >/dev/null 2>&1 && ufw app list | grep -q "Nginx Full"; then
    ufw allow 'Nginx Full'
else
    ufw allow 80/tcp
    ufw allow 443/tcp
fi
ufw default deny incoming
ufw default allow outgoing
ufw --force enable
ufw status verbose

echo "=== [4/5] Instalando unattended-upgrades y fail2ban ==="
DEBIAN_FRONTEND=noninteractive apt-get update -qq
DEBIAN_FRONTEND=noninteractive apt-get install -y -qq unattended-upgrades apt-listchanges fail2ban

cat > /etc/apt/apt.conf.d/20auto-upgrades <<'EOF'
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
APT::Periodic::AutocleanInterval "7";
EOF
systemctl enable --now unattended-upgrades

echo "=== [5/5] Configurando fail2ban con backend=systemd (Ubuntu 24.04) ==="
cat > /etc/fail2ban/jail.local <<'EOF'
[DEFAULT]
bantime = 1h
findtime = 10m
maxretry = 5
backend = systemd
ignoreip = 127.0.0.1/8 ::1

[sshd]
enabled = true
port = ssh
backend = systemd
EOF

systemctl enable fail2ban
systemctl restart fail2ban
fail2ban-client status sshd

echo ""
echo "Hardening base completado."
echo "Siguiente paso manual obligatorio:"
echo "  1) Abre OTRA terminal SSH y verifica que puedes entrar como $TARGET_USER."
echo "  2) Revisa Docs/SEGURIDAD_SERVIDOR_EC2.md para configurar /etc/agenteventas/env, Nginx y la consola de AWS."
