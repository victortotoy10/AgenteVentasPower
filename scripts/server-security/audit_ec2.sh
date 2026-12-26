#!/usr/bin/env bash
# Auditoria de seguridad de solo lectura para AWS EC2 (Ubuntu 24.04)
# Uso: bash audit_ec2.sh

set -u

echo "============================================================"
echo " AUDITORIA DE SEGURIDAD EC2 - $(hostname) ($(date -u '+%Y-%m-%d %H:%M UTC'))"
echo "============================================================"

echo -e "\n[1/7] Configuracion efectiva de SSH (sshd -T)"
if command -v sshd >/dev/null 2>&1; then
    sudo sshd -T 2>/dev/null | grep -E '^(port|permitrootlogin|passwordauthentication|kbdinteractiveauthentication|pubkeyauthentication|x11forwarding|maxauthtries) ' || echo "No se pudo leer sshd -T"
    echo "Drop-ins en /etc/ssh/sshd_config.d/:"
    ls -la /etc/ssh/sshd_config.d/ 2>/dev/null || true
else
    echo "sshd no encontrado"
fi

echo -e "\n[2/7] Estado de UFW y puertos en escucha (ss -tulpn)"
sudo ufw status verbose 2>/dev/null || echo "ufw no disponible"
echo "--- Puertos TCP/UDP escuchando ---"
sudo ss -tulpn

echo -e "\n[3/7] Nginx: server_tokens, default_server, server_name, cabeceras, cache y redirecciones"
if command -v nginx >/dev/null 2>&1; then
    sudo nginx -t 2>&1
    sudo nginx -T 2>/dev/null | grep -E 'server_tokens|default_server|ssl_reject_handshake|server_name|proxy_pass|well-known|deny all|Strict-Transport-Security|X-Content-Type-Options|X-Frame-Options|Referrer-Policy|proxy_cache|listen ' || true
    echo "--- Revision de Host Header Injection (\$http_host) y proxy_cache activo ---"
    sudo nginx -T 2>/dev/null | grep -En '^\s*[^#]*(return\s+30[1278].*\$http_host|proxy_cache(_path)?\s+)' || echo "OK: No se detectaron redirecciones con \$http_host ni proxy_cache activo."
else
    echo "nginx no instalado"
fi

echo -e "\n[4/7] Busqueda de archivos .env o .db expuestos bajo /var/www"
find /var/www -maxdepth 4 \( -name ".env" -o -name ".env.*" -o -name "*.pem" -o -name "*.key" \) -ls 2>/dev/null || true
if [ -f /etc/agenteventas/agenteventas.env ]; then
    echo "OK: /etc/agenteventas/agenteventas.env presente."
else
    echo "AVISO: /etc/agenteventas/agenteventas.env no existe todavia"
fi
ls -la /etc/agenteventas/ 2>/dev/null || echo "AVISO: /etc/agenteventas/ no existe todavia"

echo -e "\n[5/7] Unit systemd agenteventas.service (sin imprimir secretos completos)"
if [ -f /etc/systemd/system/agenteventas.service ]; then
    ls -l /etc/systemd/system/agenteventas.service
    grep -E '^(User|WorkingDirectory|ExecStart|EnvironmentFile|Environment)=' /etc/systemd/system/agenteventas.service | sed -E 's/(Environment=[^=]+=).*/\1***REDACTED***/'
    systemctl is-active agenteventas 2>&1 || true
else
    echo "No existe /etc/systemd/system/agenteventas.service"
fi

echo -e "\n[6/7] Docker (si esta instalado)"
if command -v docker >/dev/null 2>&1; then
    docker ps --format "table {{.Names}}\t{{.Ports}}"
else
    echo "Docker no instalado"
fi

echo -e "\n[7/7] Parches automaticos (unattended-upgrades) y Fail2Ban"
systemctl is-active unattended-upgrades 2>&1 || true
systemctl is-active fail2ban 2>&1 || true
sudo fail2ban-client status sshd 2>&1 || true

echo -e "\n=== Pruebas locales loopback ==="
curl -s -o /dev/null -w "GET http://127.0.0.1:5252/health => HTTP %{http_code}\n" http://127.0.0.1:5252/health || true
curl -s http://127.0.0.1:5252/health || true
echo ""
curl -s -o /dev/null -w "GET http://127.0.0.1:5252/api/analytics/demanda (sin X-Api-Key) => HTTP %{http_code}\n" http://127.0.0.1:5252/api/analytics/demanda || true
curl -s -o /dev/null -w "POST http://127.0.0.1:5252/api/whatsapp/webhook (sin firma) => HTTP %{http_code}\n" -X POST http://127.0.0.1:5252/api/whatsapp/webhook -H "Content-Type: application/json" -d '{}' || true
