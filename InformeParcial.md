Informe Técnico: Despliegue de API Webhook de WhatsApp en AWS EC2
Proyecto: Agente de Ventas WhatsApp - Power ElectriMK
Entorno de Despliegue: Producción (AWS EC2)
Sistema Operativo: Ubuntu 24.04.5 LTS
Stack Tecnológico: .NET 8 (C#), Nginx, Systemd, Certbot (Let's Encrypt), Git.

1. Arquitectura del Servidor y Entorno
El servidor fue aprovisionado en una instancia de Amazon EC2. Se configuró el entorno base instalando el SDK de .NET 8 para permitir la compilación y ejecución de la API desarrollada en C#.

Ruta del Proyecto: /var/www/AgenteVentasPower/AgentePower

Repositorio Git: origin main (Blindado y gestionado mediante variables de entorno).

Dirección IP Pública (AWS): [IP_PROTEGIDA_AWS]

2. Compilación y Configuración del Servicio (Systemd)
Para garantizar que la API se ejecute continuamente en segundo plano y se reinicie automáticamente ante fallas o reinicios del servidor, se configuró como un demonio del sistema operativo.

Compilación en Producción: Se ejecutó dotnet publish -c Release -o /var/www/AgenteVentasPower/publish para generar los binarios optimizados.

Creación del Servicio: Se creó el archivo /etc/systemd/system/agenteventas.service.

Parámetros del Servicio:

Puerto interno: 5252 (ASPNETCORE_URLS=http://localhost:5252)

Entorno: Producción (ASPNETCORE_ENVIRONMENT=Production)

Variables de Entorno Ciberseguras:
- VERIFY_TOKEN
- PHONE_NUMBER_ID
- META_TOKEN

Usuario: ubuntu

Ejecutable: /usr/bin/dotnet /var/www/AgenteVentasPower/publish/AgentePower.dll

Estado: Habilitado y en ejecución (active (running)).

3. Configuración de Red (DNS y Nginx)
Dado que Meta exige una conexión HTTPS estricta y segura para los Webhooks, se configuró un subdominio y un proxy inverso.

Registro DNS (Cloudflare):

Se creó un registro tipo A.

Nombre: agente (Subdominio: agente.powerelectrimk.com).

Destino: [IP_PROTEGIDA_AWS].

Estado del Proxy: Desactivado ("Solo DNS") para permitir la validación del certificado SSL.

Proxy Inverso (Nginx):

Instalado vía apt install nginx.

Configurado en /etc/nginx/sites-available/default.

Se configuró el bloque server para escuchar el tráfico del dominio agente.powerelectrimk.com y redirigirlo internamente al puerto 5252 (donde reside la API de .NET).

4. Seguridad y Cifrado (Certbot / Let's Encrypt)
Se aseguró el tráfico de datos mediante la instalación de un certificado SSL gratuito.

Herramienta: Instalación de certbot y python3-certbot-nginx.

Emisión: Se ejecutó certbot --nginx -d agente.powerelectrimk.com.

Resultado: Certificado generado exitosamente e instalado automáticamente en la configuración de Nginx. El tráfico HTTP ahora es redirigido forzosamente a HTTPS.

5. Integración con Meta for Developers
El último paso de infraestructura fue el enlace ("Handshake") entre la API oficial de WhatsApp y el servidor EC2.

Configuración del Webhook (Panel de Meta):

URL de devolución de llamada: https://agente.powerelectrimk.com/api/whatsapp/webhook

Token de verificación: Gestionado de forma segura mediante variable de entorno (VERIFY_TOKEN).

Suscripciones: Se activó la suscripción al campo messages.

Lógica C# de Procesamiento:

Se desarrolló la estructura DTO para mapear el JSON complejo que envía Meta.

La API deserializa los eventos entrantes y valida nulos para ignorar eventos de estado.

Prueba en Vivo: Se envió un mensaje de prueba ("prueba de envio de mensaje") desde un dispositivo móvil de pruebas (+[NUMERO_CLIENTE_PROTEGIDO]) al número de pruebas de Meta.

Resultado de Validación (Journalctl): El monitor del servidor (Logs) confirmó la recepción exitosa y la extracción del número del cliente y del cuerpo del mensaje en texto plano.

6. Endurecimiento de Seguridad en Producción (AWS EC2, Ubuntu 24.04 y AgentePower)
Para proteger el servidor en producción contra escaneos automatizados, accesos no autorizados, SSRF, inyección de webhooks falsos y exposición de secretos, se ejecutó una auditoría integral y se aplicó defensa en profundidad en cuatro capas:

6.1 Capa AWS (Infraestructura y Perímetro)
- Security Group (Reglas de entrada): Puerto 22 (SSH) restringido exclusivamente a la IP del administrador ([IP_ADMINISTRADOR_PROTEGIDA]/32). Puertos 80 y 443 abiertos (0.0.0.0/0) para permitir la operación de Meta WhatsApp Cloud API y el acceso HTTPS del personal autorizado de la empresa al CRM (crm.powerelectrimk.com protegido por autenticación de sesión con redirección 307 a /login y APIs con respuesta 401 sin credenciales). Puertos internos (3000, 5252, bases de datos y Docker) sin reglas de entrada.
- IMDSv2 Obligatorio: Se exigió HttpTokens=required en los metadatos de la instancia EC2, verificado mediante rechazo HTTP 401 ante consultas IMDSv1.
- Respaldos Automáticos (EBS Lifecycle Manager): Política diaria en AWS Data Lifecycle Manager cada 24 horas (03:00 UTC) con retención de las 7 instantáneas más recientes sobre la instancia.
- Monitoreo y Alertas de Anomalías: Presupuesto mensual configurado en AWS Budgets y alarma de CloudWatch para CPUUtilization >= 80% durante 3 períodos consecutivos de 5 minutos, confirmada vía Amazon SNS por correo electrónico.

6.2 Capa Sistema Operativo (Ubuntu 24.04 LTS)
- SSH Hardening (/etc/ssh/sshd_config.d/00-hardening.conf): PermitRootLogin no, PasswordAuthentication no, KbdInteractiveAuthentication no, PubkeyAuthentication yes, X11Forwarding no, MaxAuthTries 3 y LoginGraceTime 30, validado mediante sshd -t, sshd -T y prueba independiente de acceso por llave.
- Firewall UFW: Activado con política por defecto deny (incoming) y allow (outgoing), permitiendo únicamente OpenSSH (22/tcp) y Nginx Full (80,443/tcp).
- Fail2Ban y Parches Automáticos: Instalación y activación de fail2ban con backend = systemd (adaptado a journald en Ubuntu 24.04) y jaulas activas para sshd y nginx-botsearch; servicio unattended-upgrades verificado en estado active.
- Gestión Segura de Secretos y Respaldos SQLite: Migración de variables de entorno desde los archivos de unidad systemd hacia /etc/agenteventas/agenteventas.env y /etc/agenteventas/powercrm.env (propietario root:ubuntu, permisos chmod 640), endurecimiento de ambas unidades systemd (EnvironmentFile=, NoNewPrivileges=true, PrivateTmp=true, permisos chmod 644 root:root), restricción de permisos chmod 640 en agente_ventas.db* y programación de respaldo diario consistente en modo WAL mediante sqlite3 .backup en /var/backups/agenteventas (/etc/cron.d/agenteventas-backup, retención de 7 días).

6.3 Capa Proxy Inverso (Nginx) y Aplicación (AgentePower .NET 8)
- Nginx Hardening: Activación de server_tokens off para ocultar la versión exacta de Nginx, cabeceras Strict-Transport-Security (HSTS), X-Content-Type-Options: nosniff, X-Frame-Options: DENY y Referrer-Policy, además de bloqueo explícito (HTTP 404) para archivos ocultos (location ~ /\.(?!well-known)) y archivos sensibles (.db, .sqlite, .sqlite3, .env, .bak, .sql, .config).
- Aislamiento de Superficie: El dominio agente.powerelectrimk.com expone públicamente únicamente /api/whatsapp/webhook y /health; los endpoints internos quedan cerrados hacia Internet en Nginx (HTTP 404) y consumidos localmente por el CRM vía loopback (http://127.0.0.1:5252) con autenticación por cabecera X-Api-Key.
- Endurecimiento en Código (.NET 8):
  - Validación fail-closed en producción para META_APP_SECRET (firma criptográfica HMAC-SHA256 obligatoria en X-Hub-Signature-256), INTERNAL_API_KEY (lectura exclusiva desde cabecera X-Api-Key, eliminando paso por query string ?key=) y VERIFY_TOKEN (comparación en tiempo constante sin fallback predecible en producción).
  - Configuración de UseForwardedHeaders (restringido a loopback), UseHsts(), eliminación de cabecera Server: Kestrel (AddServerHeader = false), cabecera Permissions-Policy, rate limiting particionado por IP en webhookPolicy, AllowedHosts restringido en appsettings.json y /health público mínimo sin exponer conteo de SKUs, uptime ni uso de memoria RAM.

6.4 Resumen de Verificación en Vivo Post-Despliegue
- POST /api/whatsapp/webhook sin firma HMAC: HTTP 401 Unauthorized (rechazado).
- POST /api/whatsapp/webhook con firma HMAC-SHA256 válida: HTTP 200 OK (aceptado).
- GET https://agente.powerelectrimk.com/.env y https://crm.powerelectrimk.com/.env: HTTP 404 Not Found (bloqueados).
- GET https://agente.powerelectrimk.com/health (público): HTTP 200 OK mínimo ({"status":"ok","service":"AgentePower"}, Server: nginx sin versión).
- GET http://127.0.0.1:5252/health (con X-Api-Key): HTTP 200 OK con métricas completas (42,087 SKUs).
- GET /api/analytics/demanda externo (Nginx): HTTP 404; loopback ?key=...: HTTP 401; loopback con X-Api-Key: HTTP 200 OK.
- GET https://crm.powerelectrimk.com/ y /api/conversations sin sesión: HTTP 307 -> /login y HTTP 401 Unauthorized.
- Consulta IMDSv1 en instancia EC2: HTTP 401 Unauthorized (IMDSv2 obligatorio).

Estado Final de la Infraestructura: Fases 1, 2 y Endurecimiento de Seguridad en Producción completadas, verificadas en vivo y respaldadas.
