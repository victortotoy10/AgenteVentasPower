#!/usr/bin/env bash
# Script idempotente de endurecimiento de Nginx para AWS EC2 Ubuntu 24.04 LTS
# Aplica:
#   - server_tokens off (solo si no esta definido ya)
#   - Snippet reutilizable /etc/nginx/snippets/security-headers.conf
#   - Bloque default_server para rechazar Host desconocidos e IP directa
#     (puerto 80: return 444; puerto 443: ssl_reject_handshake on;)
#   - Respaldo automatico y rollback si nginx -t falla
#
# NO modifica tus virtual hosts existentes ni activa proxy_cache.
# Uso: sudo bash harden_nginx_ubuntu24.sh

set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
    echo "Error: ejecuta este script con sudo: sudo bash $0" >&2
    exit 1
fi

if ! command -v nginx >/dev/null 2>&1; then
    echo "Error: nginx no esta instalado en este servidor." >&2
    exit 1
fi

TIMESTAMP=$(date -u '+%Y%m%d-%H%M%S')
BACKUP_DIR="/var/backups/nginx-backup-${TIMESTAMP}"
TOKENS_CONF="/etc/nginx/conf.d/00-security-tokens.conf"
SNIPPET_CONF="/etc/nginx/snippets/security-headers.conf"
REJECT_CONF="/etc/nginx/conf.d/00-reject-unknown-hosts.conf"

echo "=== [1/5] Creando respaldo completo en ${BACKUP_DIR} ==="
mkdir -p "$BACKUP_DIR"
cp -a /etc/nginx "${BACKUP_DIR}/nginx"
echo "OK: Respaldo creado en ${BACKUP_DIR}/nginx"

rollback() {
    echo "ERROR: La validacion de Nginx fallo. Ejecutando rollback desde ${BACKUP_DIR}/nginx..." >&2
    rm -rf /etc/nginx
    cp -a "${BACKUP_DIR}/nginx" /etc/nginx
    echo "Rollback completado. Nginx conserva su configuracion previa." >&2
    exit 1
}

echo "=== [2/5] Configurando server_tokens off ==="
if grep -REq '^\s*server_tokens\s+' /etc/nginx/nginx.conf /etc/nginx/conf.d/ 2>/dev/null; then
    echo "OK: Ya existe una directiva server_tokens activa; no se crea ${TOKENS_CONF} para evitar duplicados."
else
    mkdir -p /etc/nginx/conf.d
    cat > "$TOKENS_CONF" <<'EOF'
# Generado por harden_nginx_ubuntu24.sh
server_tokens off;
EOF
    chmod 644 "$TOKENS_CONF"
    echo "OK: Creado ${TOKENS_CONF}"
fi

echo "=== [3/5] Creando snippet ${SNIPPET_CONF} ==="
mkdir -p /etc/nginx/snippets
cat > "$SNIPPET_CONF" <<'EOF'
# Generado por harden_nginx_ubuntu24.sh
# Incluir dentro de cada bloque server {} en puerto 443 con:
#   include snippets/security-headers.conf;

add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;
add_header X-Content-Type-Options "nosniff" always;
add_header X-Frame-Options "SAMEORIGIN" always;
add_header Referrer-Policy "strict-origin-when-cross-origin" always;

# Bloquear dotfiles (.env, .git) excepto ACME well-known (Certbot / Let's Encrypt)
location ~ /\.(?!well-known) {
    deny all;
    return 404;
}

# Bloquear archivos sensibles o bases de datos por si existieran en el root
location ~* \.(db|sqlite|sqlite3|env|bak|sql|config)$ {
    deny all;
    return 404;
}
EOF
chmod 644 "$SNIPPET_CONF"
echo "OK: Creado ${SNIPPET_CONF}"

echo "=== [4/5] Configurando default_server para rechazar Host desconocidos / IP directa ==="
if [ -e /etc/nginx/sites-enabled/default ] || [ -L /etc/nginx/sites-enabled/default ]; then
    if grep -q 'powerelectrimk\.com' /etc/nginx/sites-enabled/default 2>/dev/null; then
        echo "AVISO: /etc/nginx/sites-enabled/default menciona powerelectrimk.com; no se elimina automaticamente."
    else
        rm -f /etc/nginx/sites-enabled/default
        echo "OK: Eliminado /etc/nginx/sites-enabled/default (no menciona powerelectrimk.com)."
    fi
fi

# Buscar default_server activo en otros archivos (excluyendo 00-reject-unknown-hosts.conf)
EXISTING_DEFAULT=$(grep -REl '^\s*listen\s+[^;]*\bdefault_server\b' /etc/nginx/sites-enabled/ /etc/nginx/conf.d/ 2>/dev/null | grep -v "^${REJECT_CONF}$" || true)

if [ -n "$EXISTING_DEFAULT" ]; then
    echo "AVISO: Ya existe default_server en:"
    echo "$EXISTING_DEFAULT"
    echo "No se sobrescribe ni se crea ${REJECT_CONF} para evitar conflicto de Nginx. Revisalo manualmente."
else
    # Detectar si los sitios habilitados escuchan en IPv6 (excluyendo el archivo gestionado por este script)
    CHECK_FILES=()
    for f in /etc/nginx/sites-enabled/* /etc/nginx/conf.d/*.conf; do
        [ -e "$f" ] || continue
        [ "$f" = "$REJECT_CONF" ] && continue
        CHECK_FILES+=("$f")
    done

    HAS_IPV6_80=0
    HAS_IPV6_443=0
    if [ "${#CHECK_FILES[@]}" -gt 0 ]; then
        if grep -Eq '^\s*listen\s+\[::\]:80\b' "${CHECK_FILES[@]}" 2>/dev/null; then
            HAS_IPV6_80=1
        fi
        if grep -Eq '^\s*listen\s+\[::\]:443\b' "${CHECK_FILES[@]}" 2>/dev/null; then
            HAS_IPV6_443=1
        fi
    fi

    {
        echo "# Generado por harden_nginx_ubuntu24.sh"
        echo "# Rechaza conexiones con encabezado Host desconocido o acceso directo por IP."
        echo "# No afecta a Meta WhatsApp Cloud API porque Meta envia SNI y Host: agente.powerelectrimk.com."
        echo ""
        echo "server {"
        echo "    listen 80 default_server;"
        if [ "$HAS_IPV6_80" -eq 1 ]; then
            echo "    listen [::]:80 default_server;"
        fi
        echo "    server_name _;"
        echo "    return 444;"
        echo "}"
        echo ""
        echo "server {"
        echo "    listen 443 ssl default_server;"
        if [ "$HAS_IPV6_443" -eq 1 ]; then
            echo "    listen [::]:443 ssl default_server;"
        fi
        echo "    server_name _;"
        echo "    ssl_reject_handshake on;"
        echo "    return 444;"
        echo "}"
    } > "$REJECT_CONF"
    chmod 644 "$REJECT_CONF"
    echo "OK: Creado ${REJECT_CONF} (IPv6 80=${HAS_IPV6_80}, IPv6 443=${HAS_IPV6_443})"
fi

echo "=== [5/5] Validando y recargando Nginx ==="
if ! nginx -t; then
    rollback
fi

systemctl reload nginx
echo "OK: Nginx validado y recargado correctamente."
echo "Respaldo disponible en: ${BACKUP_DIR}/nginx"
echo ""
echo "=== Siguientes 2 pasos manuales breves en tus vhosts ==="
echo "  1) En los bloques server {} de puerto 443 (crm.powerelectrimk.com y agente.powerelectrimk.com),"
echo "     incluye:"
echo "       include snippets/security-headers.conf;"
echo "     (y elimina duplicados de add_header/location si ya los tenias pegados)."
echo "  2) Verifica que los bloques server {} de puerto 80 redirijan con dominio fijo:"
echo "       return 301 https://<dominio>\$request_uri;"
echo "     (NO uses \$http_host) y confirma que NO hay proxy_cache activo en CRM ni en el webhook."
echo "  Luego ejecuta: sudo nginx -t && sudo systemctl reload nginx"
