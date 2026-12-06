# Guía de Endurecimiento de Seguridad — AWS EC2 (Ubuntu 24.04) y `AgentePower`

> [!IMPORTANT]
> **ADVERTENCIA ANTES DE REDESPLEGAR `AgentePower`:**
> Tras el endurecimiento del código, `AgentePower` opera en modo **fail-closed** cuando `ASPNETCORE_ENVIRONMENT=Production`:
> 1. Si falta `INTERNAL_API_KEY`, todos los endpoints internos (`/api/proforma/*`, `/api/analytics/*`, `/api/media/*`, `/api/whatsapp/enviar-media`, `/api/conversations/*`) responderán **`401 Unauthorized`**.
> 2. Si falta `META_APP_SECRET`, `POST /api/whatsapp/webhook` responderá **`401 Unauthorized`** (Meta dejará de entregar mensajes).
> 3. Si falta `VERIFY_TOKEN`, `GET /api/whatsapp/webhook` responderá **`403 Forbidden`**.
>
> **Asegúrate de configurar `/etc/agenteventas/env` (y sincronizar `INTERNAL_API_KEY` con el CRM Next.js) ANTES de reiniciar `agenteventas.service`.**

---

## 1. Acciones que debes hacer en la Consola de AWS

Estas protecciones ocurren **fuera de Ubuntu** (capa de red e infraestructura de Amazon Web Services) y no se pueden aplicar desde código:

### 1.1 EC2 -> Security Groups (Reglas de entrada / Inbound Rules)
Ve a **EC2 -> Instances -> selecciona tu instancia -> pestaña Security -> abre el Security Group**:
- **Puerto `22` (SSH):**
  - **Problema actual:** Está abierto al público (`0.0.0.0/0` o amplio).
  - **Qué hacer:** Cámbialo de `0.0.0.0/0` a **"My IP"** (tu IP pública actual) o al rango de tu VPN/oficina. Si tu IP cambia con frecuencia, usa **AWS Systems Manager (Session Manager)** para conectarte desde la consola AWS sin exponer el puerto 22 a Internet.
- **Puertos `80` (HTTP) y `443` (HTTPS):**
  - Mantener abiertos (`0.0.0.0/0`) mientras Nginx gestione Let's Encrypt y reciba webhooks directos de Meta, **o** restringirlos únicamente a las IP de Cloudflare si activas el Proxy naranja en Cloudflare (ver nota abajo sobre Meta).
- **Puertos que NUNCA deben aparecer en Inbound Rules:**
  - `3000` (Next.js CRM), `5252` (`AgentePower`), `2375` / `2376` (Docker API), `3306` (MySQL), `5432` (PostgreSQL), `6379` (Redis), `8080`.
- **Outbound Rules (Salida):** Puedes dejar salida HTTPS (`443`) y DNS (`53`) necesarias para `graph.facebook.com`, Gemini API y `apt`.

### 1.2 Obligar IMDSv2 en la instancia EC2
El servicio de metadatos clásico (`IMDSv1`) es vulnerable a ataques SSRF si alguna app hace peticiones HTTP salientes:
1. En **EC2 -> Instances**, selecciona tu instancia.
2. **Actions -> Instance settings -> Modify instance metadata options**.
3. Cambia **IMDSv2** a **`Required`** (`HttpTokens = required`).
4. Guarda los cambios.

### 1.3 Backups automáticos (Snapshots EBS + SQLite)
- **AWS Data Lifecycle Manager (DLM):** En **EC2 -> Elastic Block Store -> Lifecycle Manager**, crea una política diaria de snapshots de tu volumen EBS (retención 7–14 días).
- **Backup consistente de SQLite:** Un snapshot en caliente puede capturar SQLite a mitad de transacción WAL. Programa en `cron` dentro del EC2 un volcado seguro con `.backup`:
  ```bash
  0 3 * * * sqlite3 /var/www/AgenteVentasPower/publish/agente_ventas.db ".backup '/var/backups/agenteventas/agente_$(date +\%F).db'"
  ```

### 1.4 Alertas de consumo y presupuesto (detección temprana de intrusión / mineros)
- **AWS Budgets:** Crea un presupuesto mensual con alerta al **80%** y **100%** del gasto esperado.
- **CloudWatch Alarm:** Crea una alarma si **CPUUtilization > 80% durante 15 minutos** o **NetworkOut** supera tu umbral normal (detecta crypto-miners o exfiltración).

### 1.5 Cloudflare DNS (`agente.powerelectrimk.com` y `crm.powerelectrimk.com`)
- Actualmente `agente.powerelectrimk.com` y `crm.powerelectrimk.com` resuelven directo a la IP pública de EC2 (Proxy **OFF** / nube gris), mientras `powerelectrimk.com` sí usa Cloudflare Proxy.
- Para **`crm.powerelectrimk.com`** (panel interno de asesores): conviene activar el **Proxy de Cloudflare (nube naranja)** con modo SSL **Full (strict)** y añadir una regla WAF / Cloudflare Access (OTP por correo) antes de llegar al servidor.
- Para **`agente.powerelectrimk.com`** (webhook de Meta): si activas Proxy naranja en Cloudflare, asegúrate de que las reglas Bot Fight Mode / WAF **no bloqueen** el User-Agent `facebookexternalhit` ni las peticiones `POST /api/whatsapp/webhook` de Meta.

---

## 2. Endurecimiento dentro del servidor Ubuntu 24.04 (por SSH)

### 2.1 Auditoría inicial (solo lectura)
Sube o copia el script [`scripts/server-security/audit_ec2.sh`](../scripts/server-security/audit_ec2.sh) y ejecútalo:
```bash
bash audit_ec2.sh
```

### 2.2 Paso previo obligatorio: proteger secretos fuera de `/var/www/`
No guardes secretos en `.env` dentro de `/var/www/` ni en texto plano dentro de `agenteventas.service` (que tiene permisos `644`).

1. Crea el directorio y archivo de secretos con permisos estrictos:
   ```bash
   sudo mkdir -p /etc/agenteventas
   sudo tee /etc/agenteventas/env > /dev/null <<'EOF'
   ASPNETCORE_ENVIRONMENT=Production
   ASPNETCORE_URLS=http://127.0.0.1:5252
   VERIFY_TOKEN=REEMPLAZA_CON_EL_MISMO_DE_META
   META_TOKEN=REEMPLAZA_CON_META_ACCESS_TOKEN
   META_APP_SECRET=REEMPLAZA_CON_META_APP_SECRET
   PHONE_NUMBER_ID=REEMPLAZA_CON_PHONE_NUMBER_ID
   GEMINI_API_KEY=REEMPLAZA_CON_GEMINI_API_KEY
   GEMINI_MODEL=gemini-2.5-flash
   INTERNAL_API_KEY=REEMPLAZA_CON_CLAVE_DE_64_HEX
   CRM_BASE_URL=https://crm.powerelectrimk.com
   EOF

   sudo chown root:ubuntu /etc/agenteventas/env
   sudo chmod 640 /etc/agenteventas/env
   ```
   *(Genera `INTERNAL_API_KEY` con `openssl rand -hex 32` y coloca **exactamente el mismo valor** en las variables de entorno del CRM Next.js como `INTERNAL_API_KEY` / cabecera `X-Api-Key`.)*
   *(Obtén `META_APP_SECRET` en **Meta for Developers -> Tu App -> Configuración de la app -> Básica -> Clave secreta de la app**.)*

2. Edita `/etc/systemd/system/agenteventas.service` para quitar los `Environment=` con secretos y usar:
   ```ini
   [Service]
   User=ubuntu
   WorkingDirectory=/var/www/AgenteVentasPower/publish
   EnvironmentFile=/etc/agenteventas/env
   ExecStart=/usr/bin/dotnet /var/www/AgenteVentasPower/publish/AgentePower.dll
   Restart=always
   RestartSec=5
   NoNewPrivileges=true
   PrivateTmp=true
   ProtectSystem=strict
   ReadWritePaths=/var/www/AgenteVentasPower/publish
   ```
   Luego recarga:
   ```bash
   sudo systemctl daemon-reload
   ```
3. Elimina cualquier `.env` residual dentro de `/var/www/` si existe.

### 2.3 Hardening de SSH, UFW, `unattended-upgrades` y `fail2ban`
Puedes revisar y ejecutar [`scripts/server-security/harden_ec2_ubuntu24.sh`](../scripts/server-security/harden_ec2_ubuntu24.sh), que automatiza de forma segura:
1. **SSH drop-in (`/etc/ssh/sshd_config.d/00-hardening.conf`):**
   - Verifica primero que existan llaves en `~/.ssh/authorized_keys` antes de desactivar contraseñas.
   - Fija `PermitRootLogin no`, `PasswordAuthentication no`, `KbdInteractiveAuthentication no`, `PubkeyAuthentication yes`, `X11Forwarding no`, `MaxAuthTries 3`.
   - Valida con `sshd -t`, verifica con `sshd -T` y recarga `ssh` (`reload ssh`).
   - **Abre SIEMPRE una segunda terminal SSH y comprueba que entras antes de cerrar tu sesión actual.**
2. **UFW:**
   - `ufw allow OpenSSH`
   - `ufw allow 'Nginx Full'`
   - `ufw default deny incoming`
   - `ufw default allow outgoing`
   - `ufw --force enable`
3. **Parches automáticos y Fail2Ban (Ubuntu 24.04):**
   - Instala `unattended-upgrades` y `fail2ban`.
   - Configura `/etc/fail2ban/jail.local` con **`backend = systemd`** (en Ubuntu 24.04 `/var/log/auth.log` puede no existir por el uso de `journald`; sin `backend = systemd`, `fail2ban` falla al iniciar `[sshd]`).

### 2.4 Hardening de Nginx (`/etc/nginx/`)
1. En `/etc/nginx/nginx.conf`, dentro de `http { ... }`, asegúrate de tener:
   ```nginx
   server_tokens off;
   ```
2. En el `server {}` de `agente.powerelectrimk.com` (puerto 443), aplica principio de mínimo privilegio:
   - Bloquea archivos ocultos (`.env`, `.git`), backups y archivos SQLite.
   - Si el CRM Next.js corre en el **mismo servidor EC2**, el CRM debe comunicarse con `http://127.0.0.1:5252` por loopback interno y **Nginx NO debe exponer a Internet** los endpoints internos `/api/proforma/*`, `/api/analytics/*`, `/api/media/*`, `/api/conversations/*` ni `/api/whatsapp/enviar-media`:
   ```nginx
   server {
       listen 443 ssl http2;
       server_name agente.powerelectrimk.com;

       # Certificados manejados por Certbot...

       add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;

       # Bloquear dotfiles (.env, .git) excepto ACME well-known
       location ~ /\.(?!well-known) {
           deny all;
           return 404;
       }

       # Bloquear archivos sensibles o bases de datos por si existieran en el root
       location ~* \.(db|sqlite|sqlite3|env|bak|sql|config)$ {
           deny all;
           return 404;
       }

       # Público solo para Meta WhatsApp Cloud API
       location = /api/whatsapp/webhook {
           proxy_pass http://127.0.0.1:5252;
           proxy_http_version 1.1;
           proxy_set_header Host $host;
           proxy_set_header X-Real-IP $remote_addr;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;
       }

       # Healthcheck público mínimo (sin métricas internas)
       location = /health {
           proxy_pass http://127.0.0.1:5252;
           proxy_set_header Host $host;
           proxy_set_header X-Real-IP $remote_addr;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;
       }

       # Cerrar cualquier otra ruta externa (el CRM consume http://127.0.0.1:5252 directo)
       location / {
           return 404;
       }
   }
   ```
   *(Si el CRM estuviera en otro servidor distinto, en lugar de `return 404;` deja el `proxy_pass` protegido además por `INTERNAL_API_KEY` vía cabecera `X-Api-Key` y lista blanca de IP en Nginx `allow <IP_CRM>; deny all;`.)*

3. En el `server {}` de `crm.powerelectrimk.com`:
   - Añade los mismos bloques de denegación de dotfiles (`location ~ /\.(?!well-known)`) y extensiones `.db/.env/.sqlite`, `add_header Strict-Transport-Security`, y verifica que `Next.js` escuche solo en `127.0.0.1:3000`.
4. Valida y recarga Nginx:
   ```bash
   sudo nginx -t && sudo systemctl reload nginx
   ```

### 2.5 Si en el futuro usas Docker
- Nunca uses `-p 8080:80` ni `-p 5252:5252`; usa siempre **`-p 127.0.0.1:5252:5252`** para que UFW/redes no queden expuestas por las reglas `iptables` de Docker.
- Nunca expongas el socket TCP de Docker (`2375` / `2376`). Usa `DOCKER_HOST=ssh://ubuntu@IP` si necesitas acceso remoto.
- Bases de datos (`3306`, `5432`, `6379`): solo en red interna de Docker o `127.0.0.1`.

---

## 3. Verificación final desde fuera y desde dentro

### Desde dentro del EC2:
```bash
bash audit_ec2.sh
```
Comprueba específicamente:
- `sudo ss -tulpn` -> `.NET` en `127.0.0.1:5252`, `Next.js` en `127.0.0.1:3000`, `nginx` en `0.0.0.0:80,443`.
- `sudo systemctl is-active unattended-upgrades fail2ban` -> ambos `active`.

### Desde tu PC / máquina externa:
```bash
# 1. Escaneo completo de los 65,535 puertos (no solo top 1000)
nmap -Pn -p- --min-rate 500 <IP_SERVIDOR_EC2>

# 2. .env bloqueado (debe responder 403 o 404, nunca 200)
curl -I https://agente.powerelectrimk.com/.env
curl -I https://crm.powerelectrimk.com/.env

# 3. Endpoints internos bloqueados sin X-Api-Key (debe dar 401 o 404)
curl -i https://agente.powerelectrimk.com/api/analytics/demanda

# 4. Webhook sin firma Meta rechazado (debe dar 401)
curl -i -X POST https://agente.powerelectrimk.com/api/whatsapp/webhook -H "Content-Type: application/json" -d '{}'

# 5. /health público no debe mostrar ramMb ni skusCount
curl -s https://agente.powerelectrimk.com/health
```
