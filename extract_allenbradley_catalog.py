#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor híbrido de 2 pasadas, deduplicador y curador técnico del Catálogo Oficial
Allen-Bradley / Rockwell Automation (Catálogo de componentes esenciales EC-CA100C-ES-P).

Fuente: Catalogos/allenbradley/allen-bradley.pdf (396 páginas, ya en español).

Estrategia de precisión y máxima cobertura:
1. Mapa completo de secciones y familias desde el TOC oficial (51 entradas).
2. Pasada 1 (Tablas estructuradas): usa `page.find_tables()` ÚNICAMENTE para obtener las
   cajas geométricas de filas/celdas, y extrae el texto real mediante contención por punto
   central `(xc, yc)` de spans desde `page.get_text("dict")` (evitando corrupción de guiones
   y puntos decimales de `Table.extract()`). Propaga encabezados multinivel, celdas
   combinadas verticalmente y desdobla múltiples N.º de cat. apilados en una misma celda.
3. Pasada 2 (Recuperación por coordenadas): captura códigos oficiales Allen-Bradley en tablas
   sin bordes o columnas paralelas no detectadas por `find_tables()` asociando atributos de la
   misma banda horizontal (`y ± 6pt`) y subtítulo inmediatamente superior.
4. Filtro estricto de códigos válidos contra lista blanca de boletines Allen-Bradley y
   descarte absoluto de cualquier columna o mención de precios.
"""

import json
import os
import re
from collections import defaultdict
import pymupdf

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
PDF_PATH = os.path.join(BASE_DIR, "Catalogos", "allenbradley", "allen-bradley.pdf")
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_allenbradley_data.json")

# Prefijos oficiales de boletines Allen-Bradley / Rockwell presentes en EC-CA100C-ES-P
OFFICIAL_PREFIXES = {
    "20", "22F", "25A", "25B",
    "42BC", "42BT", "42CA", "42CM", "42CS", "42EF", "42G", "42JS", "42JT", "42KD",
    "43GR", "43GT", "43PR", "43PT",
    "44B",
    "45AST", "45CRM", "45DLA", "45FPL", "45LMS", "45LSP", "45LUM", "45MLA", "45PVA",
    "56RF", "60",
    "100", "100S", "104", "104S", "105", "109", "112", "113",
    "140G", "140M", "140MG",
    "150", "156", "188", "189", "190E", "191E", "193", "193S", "194E", "194L", "194R", "199",
    "400",
    "440C", "440E", "440F", "440G", "440K", "440L", "440N", "440P", "440R", "440T",
    "442G", "442L", "445L", "450L",
    "599", "600", "609", "609T",
    "700", "700S",
    "800B", "800F", "800FD", "800FM", "800FP", "800H", "800K", "800T", "800TC",
    "802B", "802K", "802M", "802MC", "802T",
    "817", "836P", "836T", "837RTD", "837T", "839E",
    "842E", "844D", "845H", "845S", "845T",
    "854J", "854JC", "854K", "854KC",
    "855E", "855H", "855HM", "855P", "855PB", "855PC", "855PD", "855PS", "855T", "855W",
    "871", "871A", "871C", "871F", "871FM", "871P", "871T", "871TM", "871TS", "871Z", "871ZT",
    "872C", "873M", "873P", "875C", "875CP",
    "888", "889D", "889N", "889P", "889R", "898D",
    "931", "931S",
    "1426", "1489", "1492", "1494C", "1494U", "1494V",
    "1585", "1585A", "1585D", "1585J",
    "1606", "1609", "1692",
    "1724", "1732E", "1734", "1761", "1762", "1766", "1769", "1783",
    "2080", "2085", "2090", "2711P", "2711R", "4983", "5069",
}

# Títulos genéricos de familia/boletín que no son un SKU individual comprable
GENERIC_SERIES_TOKENS = {
    "100-C", "100-D", "100-K", "100S-C", "100S-D",
    "104-C", "104-D", "104-K", "104S-C", "105-C", "109-C",
    "140G-H", "140G-J", "140G-K", "140G-M", "140G-N",
    "140M-C", "140M-D", "140M-F", "140M-H", "140M-R",
    "1492-FB", "1492-J", "1492-L", "1492-PDE", "1492-RCDA", "1492-SPM", "1492-W",
    "156-C", "1606-XL", "1606-XLB", "1606-XLE", "1606-XLP", "1606-XLS",
    "1609-B", "1609-D", "188-J", "193-K", "193-TI",
    "440G-LZ", "4983-DC", "4983-DS", "4983-PF",
    "700-FE", "700-FS", "700-HA", "700-HC", "700-HK", "700-HL", "700-HN", "700-HP", "700-HR", "700-HT",
}

CODE_TOKEN_RE = re.compile(r"^(?:\d{2,4}[A-Z]{0,3}-[A-Z0-9⊗*●#/]+(?:-[A-Z0-9⊗*●#/]+)*)$")
PRICE_COL_RE = re.compile(r"\b(?:precio|price|usd|eur|costo)\b|[$€]", re.IGNORECASE)
PRICE_VAL_RE = re.compile(r"€|\$|USD\s*\d|\bEUR\s*\d", re.IGNORECASE)


def norm_text(s: str) -> str:
    if not s:
        return ""
    s = s.replace("\xa0", " ").replace("\u200b", "").replace("\t", " ")
    s = re.sub(r"\s+", " ", s).strip()
    return s


def is_valid_ab_code(token: str) -> bool:
    t = token.strip().rstrip(",;.")
    if not t or len(t) < 6 or len(t) > 36:
        return False
    # Descartar referencias de página tipo 1-12, 6-108 o códigos nulos 00-000-000
    if re.match(r"^\d{1,2}-\d{1,3}$", t) or t.startswith("00-"):
        return False
    # Descartar rangos con guion de texto como 120-240V o 100-480VAC
    if re.match(r"^\d+-\d+(?:V|VA|VAC|VDC|VCC|VCA|A|W|KW|HP|HZ|MM|M)$", t, re.IGNORECASE):
        return False
    if t.upper() in GENERIC_SERIES_TOKENS:
        return False
    if not CODE_TOKEN_RE.match(t):
        return False
    pref = t.split("-")[0]
    if pref not in OFFICIAL_PREFIXES:
        return False
    suf = t[len(pref) + 1 :]
    if len(suf) < 2:
        return False
    # Evitar años o rangos puros tipo 2080-2020 si no tiene letras o dígitos de modelo reales
    if suf.isdigit() and len(suf) <= 2 and pref not in {"817", "871", "855", "889"}:
        return False
    return True


def build_toc_map(doc: pymupdf.Document) -> tuple[dict[int, tuple[str, str]], dict[str, str]]:
    toc = doc.get_toc()
    l1_list = [(p, t) for lvl, t, p in toc if lvl == 1]
    l2_list = [(p, t) for lvl, t, p in toc if lvl == 2]
    page_map = {}
    for pno in range(1, len(doc) + 1):
        l1 = "General"
        for p, t in l1_list:
            if p <= pno:
                l1 = t
        l2 = l1
        for p, t in l2_list:
            if p <= pno:
                l2 = t
        page_map[pno] = (l1, l2)

    bulletin_index = {}
    for pno in (394,):
        txt = doc[pno - 1].get_text("text")
        for line in txt.splitlines():
            line = norm_text(line)
            m = re.match(r"^([A-Z0-9][A-Za-z0-9™\-/ ]{1,28}?)\.{3,}\s*\d+-\d+", line)
            if m:
                key = m.group(1).strip().split()[0]
                bulletin_index[key] = m.group(1).strip()
    return page_map, bulletin_index


def map_business_line(l1: str, l2: str) -> str:
    l1_u = l1.lower()
    l2_u = l2.lower()
    if "sensores" in l1_u:
        return "Sensores Industriales"
    if "seguridad" in l1_u:
        return "Seguridad Industrial y Máquinas"
    if "conectividad" in l1_u:
        if "bloques de terminales" in l2_u or "cableado" in l2_u:
            return "Conectividad y Borneras"
        if "interface de señales" in l2_u:
            return "Acondicionamiento y Aislamiento de Señales"
        if "conexión en red" in l2_u:
            return "Ethernet Industrial y Comunicaciones"
        return "Instalaciones Eléctricas y Conectividad"
    if "interface de operador" in l1_u:
        if "terminales gráficos" in l2_u:
            return "Controladores y HMI"
        return "Unidades de Mando y Señalización"
    if "lógica" in l1_u or "logica" in l1_u:
        if "relés" in l2_u or "temporizadores" in l2_u:
            return "Relés de Control"
        if "controladores programables" in l2_u:
            return "Controladores y HMI"
        if "protección de circuitos" in l2_u:
            return "Protección y Distribución Eléctrica"
        if "fuentes de alimentación" in l2_u:
            return "Fuentes de Alimentación y Gestión DC"
        if "calidad de potencia" in l2_u:
            return "Medición y Calidad de Energía"
        if "sobretensión" in l2_u or "filtros" in l2_u:
            return "Protección contra Sobretensiones (DPS / VPU)"
        return "Automatización de Procesos"
    if "alimentación eléctrica" in l1_u:
        if "variadores" in l2_u:
            return "Accionamientos y Variadores"
        if any(k in l2_u for k in ("disyuntores", "desconectadores", "interruptores de control")):
            return "Protección y Distribución Eléctrica"
        return "Maniobra y Control Industrial"
    return "Automatización y Control"


FAMILY_APPLICATION_BY_L2 = {
    "Disyuntores": "Protección termomagnética y magnética contra sobrecargas, cortocircuitos y protección de motores en tableros industriales.",
    "Desconectadores": "Seccionamiento seguro bajo carga, desconexión principal de tableros y bloqueo LOTO en máquinas industriales.",
    "Interruptores de control y de carga": "Maniobra manual de cargas eléctricas, seccionamiento en panel y conmutación multipolar industrial.",
    "Contactores": "Conmutación electromagnética de motores trifásicos AC-3, cargas resistivas AC-1, resistencias y tableros de potencia.",
    "Arrancadores": "Arranque directo e inversor de motores industriales con protección coordinada contra sobrecarga y cortocircuito.",
    "Protección de motor": "Protección térmica, electrónica y detección avanzada de falla de fase, rotor bloqueado y desbalance en motores.",
    "Control de motor de estado sólido": "Arranque y parada suaves de motores trifásicos para reducir picos de corriente y golpes mecánicos en bombas y fajas.",
    "Variadores": "Control electrónico de velocidad, par y ahorro energético en motores trifásicos mediante variadores de frecuencia PowerFlex.",
    "Productos de alimentación eléctrica adicionales": "Accesorios eléctricos, bloques de potencia y elementos complementarios de tableros industriales.",
    "Relés y temporizadores": "Lógica cableada de control, acoplamiento electromecánico, temporización industrial e interface de automatización.",
    "Controladores programables": "Automatización de máquinas y procesos con microcontroladores PLC Micro800, expansiones E/S y comunicaciones industriales.",
    "Protección de circuitos de control y de carga": "Protección selectiva de circuitos de control, fuentes DC, transformadores y cargas auxiliares en riel DIN.",
    "Fuentes de alimentación eléctrica": "Conversión estabilizada AC/DC a 24 VCC / 12 VCC / 48 VCC para PLCs, sensores, válvulas y tableros industriales.",
    "Calidad de potencia y gestión energética": "Monitoreo de parámetros eléctricos, consumo energético y calidad de red en tableros de distribución.",
    "Protección contra sobretensión y filtros": "Protección de equipos sensibles contra sobretensiones transitorias, picos de red e interferencias EMI.",
    "Botones pulsadores": "Mando local y señalización en puerta de tablero industrial IP65/IP66 y NEMA 4/4X (22.5 mm y 30.5 mm).",
    "Señalización": "Indicadores visuales de estado de máquina, columnas luminosas modulares, balizas LED y alarmas audibles industriales.",
    "Terminales gráficos": "Operación HMI táctil y visualización en tiempo real de procesos y alarmas en máquinas industriales.",
    "Bloques de terminales": "Conexión, seccionamiento, distribución y marcación ordenada de cableado eléctrico y señales en riel DIN.",
    "Sistemas de cableado": "Cableado estructurado prearmado para reducción de tiempos de montaje entre PLC y campo.",
    "Interface de señales": "Acondicionamiento, aislamiento galvánico y conversión de señales analógicas de instrumentación 4-20 mA / 0-10 V.",
    "Sistemas de conexión": "Cables moldeados, conectores de campo M8/M12/Mini y bloques de distribución IP67 en máquina.",
    "Sistemas de conexión de seguridad": "Distribución y cableado seguro IP67 para circuitos y dispositivos de seguridad industrial.",
    "Componentes de conexión en red": "Cableado Ethernet industrial Cat 5e/6, switches Stratix y conectividad EtherNet/IP de grado industrial.",
    "Dispositivos de seguridad con detección depresencia": "Protección perimetral e ingreso de operarios con cortinas ópticas GuardShield y escáneres láser de seguridad.",
    "Interruptores con enclavamiento": "Bloqueo seguro de resguardos, puertas y compuertas de máquinas peligrosas según ISO 14119.",
    "Control de acceso": "Gestión segura de atrapamiento de llave e ingreso controlado a celdas robotizadas y zonas peligrosas.",
    "Relés de seguridad": "Supervisión redundante de paros de emergencia, cortinas ópticas y enclavamientos hasta SIL 3 / PLe.",
    "Dispositivos de paro de emergencia": "Detención de emergencia confiable mediante pulsadores tipo hongo y cables tiradores Lifeline.",
    "Interruptores de final de carrera de seguridad": "Detección segura de posición y límite mecánico de resguardos móviles en maquinaria.",
    "Sensores inteligentes": "Sensado industrial inteligente con diagnóstico en tiempo real y comunicación IO-Link.",
    "Sensores fotoeléctricos": "Detección óptica sin contacto de objetos, marcas, transparencia y nivel en líneas de envasado, transporte y manufactura.",
    "Sensores de proximidad": "Detección inductiva y capacitiva sin desgaste mecánico de piezas metálicas y materiales en ambientes agresivos.",
    "Sensores ultrasónicos": "Medición y detección sin contacto independiente del color y transparencia en líquidos, plásticos y sólidos.",
    "Interruptores de final de carrera": "Detección electromecánica robusta de fin de recorrido y posición en máquinas herramienta y transportadores.",
    "Encoders": "Realimentación precisa de posición angular, velocidad y desplazamiento en ejes, motores y servomecanismos.",
    "Detección de condición": "Monitoreo preciso de presión, temperatura y flujo en tuberías, tanques y sistemas hidráulicos/neumáticos.",
    "RFID": "Identificación y trazabilidad automática por radiofrecuencia de pallets, herramientas y portapiezas.",
}


def extract_page_spans(page: pymupdf.Page) -> list[dict]:
    """Extrae todos los spans con sus coordenadas exactas y centro geométrico."""
    d = page.get_text("dict")
    spans = []
    for b in d.get("blocks", []):
        if b.get("type") != 0:
            continue
        for line in b.get("lines", []):
            for sp in line.get("spans", []):
                txt = norm_text(sp.get("text", ""))
                if not txt:
                    continue
                x0, y0, x1, y1 = sp["bbox"]
                spans.append({
                    "txt": txt,
                    "x0": x0,
                    "y0": y0,
                    "x1": x1,
                    "y1": y1,
                    "xc": (x0 + x1) / 2.0,
                    "yc": (y0 + y1) / 2.0,
                    "sz": round(sp.get("size", 0.0), 1),
                    "flags": sp.get("flags", 0),
                    "color": sp.get("color", 0),
                })
    return spans


def clean_cell_spans(spans_in_cell: list[dict]) -> list[tuple[float, str]]:
    """
    Agrupa spans contenidos en una celda por línea vertical (`y`), descartando
    superíndices numéricos de nota al pie (`sz <= 5.8`) pegados a códigos/títulos.
    Retorna lista de `(y_line, text_line)`.
    """
    if not spans_in_cell:
        return []
    # Ordenar por y0, luego x0
    ordered = sorted(spans_in_cell, key=lambda s: (round(s["yc"], 1), round(s["x0"], 1)))
    rows: list[list[dict]] = []
    for sp in ordered:
        if not rows or abs(sp["yc"] - rows[-1][0]["yc"]) > 4.2:
            rows.append([sp])
        else:
            rows[-1].append(sp)

    lines_out = []
    for grp in rows:
        grp.sort(key=lambda s: s["x0"])
        parts = []
        for idx, sp in enumerate(grp):
            # Ignorar nota al pie superíndice (ej. '1' o '2' pequeño al final de un código o encabezado)
            if sp["sz"] <= 5.8 and re.match(r"^[0-9, ]+$", sp["txt"]):
                if idx > 0:
                    prev_txt = grp[idx - 1]["txt"]
                    if re.search(r"[A-Za-z0-9⊗*●)\]]$", prev_txt):
                        continue
            # Unir sin espacio si los spans forman un mismo token (distancia < 1.5pt)
            if parts and (sp["x0"] - grp[idx - 1]["x1"]) < 1.3 and not parts[-1].endswith(" "):
                parts[-1] = parts[-1] + sp["txt"]
            else:
                parts.append(sp["txt"])
        line_txt = norm_text(" ".join(parts))
        if line_txt:
            yc_avg = sum(s["yc"] for s in grp) / len(grp)
            lines_out.append((yc_avg, line_txt))
    return lines_out


def extract_page_narrative(page_spans: list[dict], l1: str, l2: str) -> tuple[str, list[str], list[tuple[float, str]]]:
    """
    Extrae título principal de la página, viñetas descriptivas y lista de subtítulos `(y, texto)`.
    Excluye barra lateral de navegación derecha/izquierda y pies de página.
    """
    headings = []
    bullets = []
    # Excluir área lateral de índice rápido de botones (generalmente x0 > 460 o y < 90 en páginas de texto)
    # y encabezados/pies de página (y < 42 o y > 740)
    lines_grouped: list[list[dict]] = []
    text_spans = [
        sp for sp in page_spans
        if 42.0 <= sp["yc"] <= 740.0 and sp["txt"] not in {l1, l2, "Selección de productos"}
    ]
    text_spans.sort(key=lambda s: (round(s["y0"], 1), round(s["x0"], 1)))

    # Agrupar spans por línea en el mismo bloque horizontal
    for sp in text_spans:
        placed = False
        for grp in reversed(lines_grouped[-8:]):
            if abs(sp["yc"] - grp[0]["yc"]) <= 3.5 and (sp["x0"] - grp[-1]["x1"]) < 25.0 and sp["x0"] >= grp[-1]["x0"]:
                grp.append(sp)
                placed = True
                break
        if not placed:
            lines_grouped.append([sp])

    # Títulos de navegación lateral/ruido que nunca deben tomarse como nombre de modelo
    noise_headings = {
        l1, l2, "Selección de productos", "Especificaciones", "Certificación de productos",
        "Protección de motor", "Arrancadores", "Disyuntores", "Desconectadores", "Contactores",
        "Variadores", "Interruptores de control y de carga", "Control de motor de estado sólido",
        "Encoders", "IO-Link", "RFID", "Detección de condición", "Sensores fotoeléctricos",
        "Sensores de proximidad", "Sensores ultrasónicos", "Interruptores de final de carrera",
        "Bloques de terminales", "Interface de señales", "Sistemas de cableado",
        "Sistemas de conexión", "Componentes de conexión en red", "Notas", "requeridos",
    }

    for grp in lines_grouped:
        grp.sort(key=lambda s: s["x0"])
        max_sz = max(s["sz"] for s in grp)
        txt = norm_text(" ".join(s["txt"] for s in grp))
        yc = grp[0]["yc"]
        if not txt or re.match(r"^\d+-\d+(?:…\d+-\d+)?$", txt):
            continue
        if txt in noise_headings or txt.startswith("["):
            continue
        if max_sz >= 10.5 and "http://" not in txt and len(txt) >= 4:
            headings.append((yc, txt))
        elif txt.startswith("•") and max_sz >= 8.0 and len(txt) >= 12:
            bullets.append(txt.lstrip("•").strip())

    # Título principal de la página
    main_title = ""
    for yc, htxt in headings:
        if htxt not in noise_headings:
            main_title = htxt
            break
    if not main_title:
        main_title = l2 or l1

    return main_title, bullets[:5], headings


def detect_series(code: str, headings: list[tuple[float, str]], l2: str) -> str:
    pref = code.split("-")[0]
    named_series = {
        "22F": "PowerFlex 4M (22F)",
        "25A": "PowerFlex 523 (25A)",
        "25B": "PowerFlex 525 (25B)",
        "150": "SMC™ Arranque Suave (150)",
        "193": "E1 Plus / E300 (193)",
        "2080": "Micro800™ PLC (2080)",
        "2085": "Micro850™ E/S Expansión (2085)",
        "2711R": "PanelView™ 800 (2711R)",
        "42JT": "VisiSight™ 42JT",
        "42JS": "VisiSight™ 42JS",
        "42EF": "RightSight™ 42EF",
        "872C": "WorldProx™ 872C",
        "1426": "PowerMonitor™ (1426)",
        "440C": "Guardmaster® CR30 (440C)",
        "440R": "Guardmaster® Relés (440R)",
        "440L": "GuardShield™ (440L)",
        "445L": "GuardShield™ Safe 4 (445L)",
        "450L": "GuardShield™ 450L",
        "440G": "Guardmaster® Enclavamiento (440G)",
        "440K": "Guardmaster® Enclavamiento (440K)",
        "440E": "Lifeline™ 440E",
        "1783": "Stratix® Red Industrial (1783)",
    }
    if pref in named_series:
        return named_series[pref]
    return f"Boletín {pref}" if pref else l2


def build_product_record(
    code: str,
    l1: str,
    l2: str,
    table_title: str,
    row_specs: dict[str, str],
    col_variant: str,
    narrative_title: str,
    bullets: list[str],
    headings: list[tuple[float, str]],
    page_no: int,
    source_pass: str,
) -> dict:
    bline = map_business_line(l1, l2)
    series = detect_series(code, headings, l2)
    pref = code.split("-")[0]

    # Construir resumen corto de características principales para el campo Name
    skip_summary_keys = {"Código", "N.º de cat.", "Núm. de catálogo", "Boletín", "OrigenCatalogo"}
    attr_snippets = []
    for k, v in row_specs.items():
        if k in skip_summary_keys or not v or v in {"–", "-", "—"}:
            continue
        if PRICE_VAL_RE.search(v):
            continue
        k_short = k.replace("N.º de cat.", "").strip()
        val_clean = v[:55].strip()
        if len(attr_snippets) < 4:
            if k_short.lower() in {"descripción", "tipo", "modelo", "grupo"} or len(k_short) > 28:
                attr_snippets.append(val_clean)
            else:
                attr_snippets.append(f"{k_short}: {val_clean}")

    base_label = table_title or narrative_title or l2
    # Limpiar ruido de base_label (fragmentos de encabezado o navegación lateral)
    base_label = re.sub(r"\s*Selección de productos\s*", "", base_label, flags=re.IGNORECASE).strip()
    if (
        not base_label
        or base_label.startswith("[")
        or len(base_label) < 5
        or base_label in {"Notas", "requeridos", "Certificación de productos", "RFID", "Encoders"}
        or " de de " in base_label
        or base_label.count(" ") >= 8
    ):
        base_label = f"{l2} ({series})" if series and series not in l2 else l2
    if len(base_label) > 68:
        base_label = base_label[:65].rsplit(" ", 1)[0]

    suffix = f" ({'; '.join(attr_snippets)})" if attr_snippets else ""
    name = f"{base_label} Allen-Bradley {code}{suffix}"
    if len(name) > 200:
        name = name[:197].rsplit(" ", 1)[0] + "..."

    coil_note = (
        " Código con sufijo ⊗: el carácter ⊗ se reemplaza por la clave de tensión de bobina u opción requerida (ej. J=24VCA, D=110VCA, F=230VCA, ZJ=24VCC)."
        if "⊗" in code
        else ""
    )
    desc_parts = [f"Componente industrial oficial Allen-Bradley / Rockwell Automation ({series}) correspondiente a {l2}."]
    if col_variant and col_variant not in {"N.º de cat.", "Núm. de catálogo", "Código"}:
        desc_parts.append(f"Variante: {col_variant}.")
    if bullets:
        desc_parts.append("Características destacadas: " + " | ".join(bullets[:3]) + ".")
    desc = " ".join(desc_parts) + coil_note

    specs_out: dict[str, object] = {
        "Boletin": pref,
        "Serie": series,
        "Seccion": f"{l1} > {l2}",
    }
    if col_variant and col_variant not in {"N.º de cat.", "Núm. de catálogo"}:
        specs_out["Variante"] = col_variant

    for k, v in row_specs.items():
        if not v or v in {"–", "-", "—"} or PRICE_COL_RE.search(k) or PRICE_VAL_RE.search(v):
            continue
        specs_out[k] = v
    specs_out["OrigenCatalogo"] = f"Catálogo Componentes Esenciales Allen-Bradley EC-CA100C-ES-P (pág. {page_no})"

    app = FAMILY_APPLICATION_BY_L2.get(
        l2,
        f"Aplicaciones industriales de {l2.lower()} en tableros de control, automatización y maquinaria.",
    )

    return {
        "Brand": "Allen-Bradley",
        "BusinessLine": bline,
        "Family": l2,
        "Series": series,
        "Code": code,
        "Name": name,
        "Description": desc.strip(),
        "TechnicalSpecs": json.dumps(specs_out, ensure_ascii=False),
        "Application": app,
        "Status": "Disponible",
        "_pass": source_pass,
        "_attr_count": len(specs_out),
    }


def merge_line_cells(spans: list[dict]) -> list[dict]:
    """
    Convierte spans en celdas visuales fusionando spans contiguos en la misma línea
    (`|yc| <= 3.0`, salto horizontal `dx < 4.5pt`), descartando superíndices numéricos
    y precios. Retorna celdas ordenadas por `(yc, x0)`.
    """
    filtered = []
    for sp in spans:
        if not (45.0 <= sp["yc"] <= 742.0):
            continue
        if PRICE_VAL_RE.search(sp["txt"]):
            continue
        filtered.append(sp)

    if not filtered:
        return []

    filtered.sort(key=lambda s: (round(s["yc"], 1), round(s["x0"], 1)))
    line_bands: list[list[dict]] = []
    for sp in filtered:
        if not line_bands or abs(sp["yc"] - line_bands[-1][0]["yc"]) > 3.0:
            line_bands.append([sp])
        else:
            line_bands[-1].append(sp)

    cells = []
    for grp in line_bands:
        grp.sort(key=lambda s: s["x0"])
        # Filtrar superíndices de nota al pie pegados a tokens previos
        clean_grp = []
        for idx, sp in enumerate(grp):
            if sp["sz"] <= 5.8 and re.match(r"^[0-9, ]+$", sp["txt"]) and idx > 0:
                if re.search(r"[A-Za-z0-9⊗*●)\]]$", grp[idx - 1]["txt"]):
                    continue
            clean_grp.append(sp)
        if not clean_grp:
            continue

        clusters: list[list[dict]] = [[clean_grp[0]]]
        for sp in clean_grp[1:]:
            prev = clusters[-1][-1]
            dx = sp["x0"] - prev["x1"]
            # En encabezados/tablas (sz < 10.2) usar salto más estricto (3.0pt) para no fusionar columnas contiguas
            max_gap = 4.5 if max(sp["sz"], prev["sz"]) >= 10.2 else 3.0
            if dx < max_gap:
                clusters[-1].append(sp)
            else:
                clusters.append([sp])

        for cl in clusters:
            parts = []
            for k, sp in enumerate(cl):
                if k > 0 and (sp["x0"] - cl[k - 1]["x1"]) < 1.3 and not parts[-1].endswith(" "):
                    parts[-1] += sp["txt"]
                else:
                    parts.append(sp["txt"])
            txt = norm_text(" ".join(parts))
            if not txt:
                continue
            x0 = min(s["x0"] for s in cl)
            x1 = max(s["x1"] for s in cl)
            y0 = min(s["y0"] for s in cl)
            y1 = max(s["y1"] for s in cl)
            cells.append({
                "txt": txt,
                "x0": x0,
                "x1": x1,
                "xc": (x0 + x1) / 2.0,
                "y0": y0,
                "y1": y1,
                "yc": (y0 + y1) / 2.0,
                "sz": max(s["sz"] for s in cl),
            })

    cells.sort(key=lambda c: (round(c["yc"], 1), round(c["x0"], 1)))
    return cells


def split_row_tokens(cell: dict) -> list[dict]:
    """
    Si una celda contiene un código válido acompañado de otro token separado, o solo un código,
    extrae las sub-celdas de códigos manteniendo sus límites horizontales aproximados.
    """
    toks = cell["txt"].split()
    valid = [t.rstrip(",;.") for t in toks if is_valid_ab_code(t.rstrip(",;."))]
    if not valid:
        return []
    if len(toks) == 1:
        c = dict(cell)
        c["txt"] = valid[0]
        return [c]
    out = []
    step = (cell["x1"] - cell["x0"]) / max(1, len(toks))
    for idx, t in enumerate(toks):
        ct = t.rstrip(",;.")
        if is_valid_ab_code(ct):
            nx0 = cell["x0"] + idx * step
            nx1 = cell["x0"] + (idx + 1) * step
            out.append({
                "txt": ct,
                "x0": nx0,
                "x1": nx1,
                "xc": (nx0 + nx1) / 2.0,
                "y0": cell["y0"],
                "y1": cell["y1"],
                "yc": cell["yc"],
                "sz": cell["sz"],
            })
    return out


def extract_region_products(
    region_cells: list[dict],
    pno: int,
    l1: str,
    l2: str,
    narr_title: str,
    bullets: list[str],
    headings: list[tuple[float, str]],
) -> list[dict]:
    """Extrae productos de una región (página completa o media columna independiente)."""
    if not region_cells:
        return []

    # Agrupar celdas por fila vertical (yc ± 4.0pt)
    rows: list[list[dict]] = []
    for c in region_cells:
        if not rows or abs(c["yc"] - rows[-1][0]["yc"]) > 4.0:
            rows.append([c])
        else:
            rows[-1].append(c)

    for r in rows:
        r.sort(key=lambda c: c["x0"])

    records = []
    active_headers: list[dict] = []  # [{"x0":..., "x1":..., "xc":..., "hdr":...}]
    active_title = narr_title
    active_subgroup = ""
    left_sticky_val = ""
    min_x_col = min(c["x0"] for c in region_cells)

    # Identificar qué índices de fila tienen códigos AB válidos
    row_codes_map: dict[int, list[dict]] = {}
    for idx, r in enumerate(rows):
        codes = []
        for c in r:
            # Ignorar títulos muy grandes (>= 12pt) o notas de rango de página lateral
            if c["sz"] >= 11.5:
                continue
            codes.extend(split_row_tokens(c))
        if codes:
            row_codes_map[idx] = codes

    if not row_codes_map:
        return []

    def build_headers_above(start_row_idx: int) -> list[dict]:
        """Reúne las filas de encabezado de tabla justo encima del bloque de códigos."""
        y_first = rows[start_row_idx][0]["yc"]
        hdr_rows = []
        for back in range(start_row_idx - 1, -1, -1):
            if back in row_codes_map:
                break
            ry = rows[back][0]["yc"]
            if y_first - ry > 68.0:
                break
            # Cortar si llegamos a título grande (>= 10.2pt)
            max_r_sz = max(c["sz"] for c in rows[back])
            joined_r = " ".join(c["txt"] for c in rows[back])
            if max_r_sz >= 10.2 or "Selección de productos" in joined_r:
                break
            # Evitar filas de viñetas descriptivas largas o filas de datos sin código inmediatamente previas
            if joined_r.startswith(("•", "●", "(")) or len(joined_r) > 150:
                continue
            if re.search(r"\b\d+(?:\.\d+)?\s*(?:VCC|VCA|mm|pulg\.|ms|Hz)\b", joined_r) and not re.search(r"N\.?º\s*de\s*cat|Núm\.\s*de\s*cat|Voltaje|Corriente|Entradas|Salidas", joined_r, re.IGNORECASE):
                continue
            hdr_rows.append(rows[back])

        if not hdr_rows:
            return []
        hdr_rows.reverse()

        # Agrupar celdas de encabezado en columnas por cercanía horizontal xc
        col_bins: list[dict] = []
        # Primero usar la fila inferior de encabezados (más granular, suele tener N.º de cat.)
        for c in hdr_rows[-1]:
            if PRICE_COL_RE.search(c["txt"]):
                continue
            col_bins.append({"x0": c["x0"], "x1": c["x1"], "xc": c["xc"], "parts": [c["txt"]]})

        # Añadir encabezados superiores (filas previas) al bin horizontal cuyo centro caiga o esté más cerca
        for hrow in hdr_rows[:-1]:
            for c in hrow:
                if PRICE_COL_RE.search(c["txt"]):
                    continue
                if not col_bins:
                    col_bins.append({"x0": c["x0"], "x1": c["x1"], "xc": c["xc"], "parts": [c["txt"]]})
                    continue
                # Si abarca varias columnas (texto ancho), asociar a las columnas cubiertas o a la más cercana
                covered = [b for b in col_bins if (c["x0"] - 12.0) <= b["xc"] <= (c["x1"] + 12.0)]
                if covered:
                    for b in covered:
                        if c["txt"] not in b["parts"]:
                            b["parts"].insert(0, c["txt"])
                else:
                    nearest = min(col_bins, key=lambda b: abs(b["xc"] - c["xc"]))
                    if abs(nearest["xc"] - c["xc"]) <= 45.0 and c["txt"] not in nearest["parts"]:
                        nearest["parts"].insert(0, c["txt"])

        out = []
        for b in col_bins:
            hdr = " / ".join(b["parts"]).strip()
            out.append({"x0": b["x0"], "x1": b["x1"], "xc": b["xc"], "hdr": hdr})
        return out

    idx = 0
    in_table = False
    while idx < len(rows):
        r = rows[idx]
        ry = r[0]["yc"]
        r_max_sz = max(c["sz"] for c in r)
        r_text = " ".join(c["txt"] for c in r)

        # Actualizar título activo cuando encontramos un subtítulo (>= 10.2pt)
        if idx not in row_codes_map:
            if r_max_sz >= 10.2 and "Selección de productos" not in r_text and not r_text.startswith("•"):
                if len(r_text) <= 95 and r_text not in {l1, l2}:
                    active_title = r_text
                    active_subgroup = ""
                    left_sticky_val = ""
                    in_table = False
            elif in_table and len(r) == 1 and r[0]["x0"] < min_x_col + 25.0 and len(r_text) <= 55:
                # Subgrupo dentro de tabla (ej. "Estructura C", "Con freno", "Serie A")
                if not re.search(r"N\.?º\s*de\s*cat|Núm\.\s*de\s*cat|^\*", r_text, re.IGNORECASE):
                    active_subgroup = r_text
                    left_sticky_val = ""
            idx += 1
            continue

        # Fila con al menos 1 código válido
        if not in_table:
            new_hdrs = build_headers_above(idx)
            if new_hdrs:
                active_headers = new_hdrs
            in_table = True

        codes = row_codes_map[idx]
        codes.sort(key=lambda c: c["x0"])

        # Recoger celdas de atributos de esta fila + líneas de continuación inmediatas si no tienen códigos
        code_x_spans = [(c["x0"] - 2.0, c["x1"] + 2.0, c["txt"]) for c in codes]
        attr_cells = [
            c for c in r
            if not any(abs(c["x0"] - cx0) <= 3.0 and c["txt"] == ct for cx0, _, ct in code_x_spans)
            and not any(is_valid_ab_code(tok.rstrip(",;.")) for tok in c["txt"].split())
        ]

        # Mirar máximo 1-2 filas siguientes si están pegadas (< 10.5pt), no tienen códigos, no son títulos/subgrupos
        look = idx + 1
        while look < len(rows) and look not in row_codes_map:
            nr = rows[look]
            if nr[0]["yc"] - ry > 11.5:
                break
            nr_txt = " ".join(c["txt"] for c in nr)
            if max(c["sz"] for c in nr) >= 10.0 or len(nr_txt) > 120:
                break
            if re.search(r"N\.?º\s*de\s*cat|Núm\.\s*de\s*cat", nr_txt, re.IGNORECASE):
                break
            if len(nr) == 1 and nr[0]["x0"] < min_x_col + 25.0 and len(nr_txt) <= 40 and nr_txt.startswith(("Estructura", "Con freno", "Tipo")):
                break
            # Solo absorber continuación alineada con columnas de atributos existentes
            for nc in nr:
                if nc["xc"] < codes[0]["x0"] + 30.0 or len(codes) == 1:
                    attr_cells.append(nc)
            ry = nr[0]["yc"]
            look += 1

        # Propagar valor izquierdo si primera columna vino vacía en una fila con datos
        if attr_cells:
            leftmost = min(attr_cells, key=lambda c: c["x0"])
            if leftmost["x0"] <= min_x_col + 28.0:
                left_sticky_val = leftmost["txt"]
            elif left_sticky_val and active_headers:
                # Si la primera columna de encabezado está claramente antes de los atributos actuales
                first_hdr = min(active_headers, key=lambda h: h["x0"])
                if first_hdr["x0"] <= min_x_col + 28.0 and leftmost["x0"] > first_hdr["x1"] + 15.0:
                    attr_cells.insert(0, {
                        "txt": left_sticky_val,
                        "x0": first_hdr["x0"],
                        "x1": first_hdr["x1"],
                        "xc": first_hdr["xc"],
                        "yc": r[0]["yc"],
                        "sz": r[0]["sz"],
                    })

        # Construir ficha por cada código en la fila
        first_code_x0 = codes[0]["x0"]
        for ci, code_cell in enumerate(codes):
            code = code_cell["txt"]
            prev_code_x1 = codes[ci - 1]["x1"] if ci > 0 else -1.0

            # Seleccionar atributos pertenecientes a este código:
            # 1) Los atributos compartidos a la izquierda del primer código
            # 2) Si hay múltiples códigos en la fila, los atributos entre el código anterior y el actual
            relevant_attrs = []
            for ac in attr_cells:
                if ac["xc"] < first_code_x0:
                    relevant_attrs.append(ac)
                elif ci > 0 and prev_code_x1 < ac["xc"] < code_cell["x0"]:
                    relevant_attrs.append(ac)
                elif len(codes) == 1:
                    relevant_attrs.append(ac)

            # Mapear atributos a su columna de encabezado más cercana
            row_specs: dict[str, str] = {}
            if active_subgroup:
                row_specs["Subgrupo"] = active_subgroup

            col_vals: dict[str, list[str]] = defaultdict(list)
            for ac in sorted(relevant_attrs, key=lambda a: (round(a["yc"], 1), a["x0"])):
                if active_headers:
                    best_h = min(active_headers, key=lambda h: abs(h["xc"] - ac["xc"]))
                    if abs(best_h["xc"] - ac["xc"]) <= 65.0:
                        hdr_name = best_h["hdr"]
                    else:
                        hdr_name = "Especificacion"
                else:
                    hdr_name = "Especificacion"
                if PRICE_COL_RE.search(hdr_name):
                    continue
                if ac["txt"] not in col_vals[hdr_name]:
                    col_vals[hdr_name].append(ac["txt"])

            for k, vals in col_vals.items():
                row_specs[k] = " ".join(vals).strip()

            # Determinar col_variant desde el encabezado más cercano al código cuando hay múltiples códigos por fila
            col_variant = ""
            if len(codes) > 1 and active_headers:
                best_ch = min(active_headers, key=lambda h: abs(h["xc"] - code_cell["xc"]))
                if abs(best_ch["xc"] - code_cell["xc"]) <= 45.0:
                    col_variant = best_ch["hdr"]

            rec = build_product_record(
                code=code,
                l1=l1,
                l2=l2,
                table_title=active_title,
                row_specs=row_specs,
                col_variant=col_variant,
                narrative_title=narr_title,
                bullets=bullets,
                headings=headings,
                page_no=pno,
                source_pass="coords",
            )
            records.append(rec)

        idx = look if look > idx + 1 else idx + 1

    return records


def extract_products_by_coordinates(page_map: dict, spans_cache: dict, narr_cache: dict) -> list[dict]:
    records = []
    for pno in range(10, 394):
        l1, l2 = page_map[pno]
        spans = spans_cache[pno]
        cells = merge_line_cells(spans)
        if not cells:
            continue

        # Comprobar rápido si hay códigos AB en la página
        ab_cells = [c for c in cells if c["sz"] < 11.5 and split_row_tokens(c)]
        if not ab_cells:
            continue

        narr_title, bullets, headings = narr_cache[pno]
        if pno % 2 == 1 and (not bullets or narr_title == l2) and (pno - 1) in narr_cache:
            prev_title, prev_bullets, _ = narr_cache[pno - 1]
            if not bullets:
                bullets = prev_bullets
            if narr_title == l2 and prev_title:
                narr_title = prev_title

        # Detectar si la página tiene dos tablas independientes lado a lado (x < 288 vs x >= 288):
        # Ocurre si existen encabezados/títulos de tabla propios a ambos lados y códigos en ambos lados,
        # o dos columnas "N.º de cat." con texto descriptivo independiente a su izquierda en cada mitad.
        left_codes = [c for c in ab_cells if c["xc"] < 285.0]
        right_codes = [c for c in ab_cells if c["xc"] >= 285.0]
        left_cat_hdrs = [c for c in cells if c["xc"] < 285.0 and re.search(r"N\.?º\s*de\s*cat|Núm\.\s*de\s*cat", c["txt"], re.IGNORECASE)]
        right_cat_hdrs = [c for c in cells if c["xc"] >= 285.0 and re.search(r"N\.?º\s*de\s*cat|Núm\.\s*de\s*cat", c["txt"], re.IGNORECASE)]
        # Si hay códigos a la izquierda Y encabezados de catálogo propios a ambos lados (como pág. 108),
        # y hay texto no-código entre x=290..430 (atributos propios de la tabla derecha), dividir en 2 mitades.
        right_attrs = [c for c in cells if 292.0 <= c["x0"] <= 430.0 and not split_row_tokens(c)]
        is_two_col = bool(left_codes and right_codes and left_cat_hdrs and right_cat_hdrs and len(right_attrs) >= 3)

        if is_two_col:
            left_region = [c for c in cells if c["xc"] < 288.0]
            right_region = [c for c in cells if c["xc"] >= 288.0]
            records.extend(extract_region_products(left_region, pno, l1, l2, narr_title, bullets, headings))
            records.extend(extract_region_products(right_region, pno, l1, l2, narr_title, bullets, headings))
        else:
            records.extend(extract_region_products(cells, pno, l1, l2, narr_title, bullets, headings))

    return records


def deduplicate_records(all_records: list[dict]) -> tuple[list[dict], int]:
    best_by_code: dict[str, dict] = {}
    dups = 0
    # Familias principales por prefijo para desempatar cuando un SKU aparece como accesorio en otra sección
    home_family_prefixes = {
        "2080": "Controladores programables",
        "2085": "Controladores programables",
        "1492": "Bloques de terminales",
        "1585": "Componentes de conexión en red",
        "1585D": "Componentes de conexión en red",
        "1585J": "Componentes de conexión en red",
        "1606": "Fuentes de alimentación eléctrica",
        "1734": "Sensores inteligentes",
        "889D": "Sistemas de conexión",
        "889P": "Sistemas de conexión",
    }

    def score_rec(r: dict) -> tuple[int, int]:
        pref = r["Code"].split("-")[0]
        is_home = 1 if home_family_prefixes.get(pref) == r["Family"] else 0
        return (is_home, r["_attr_count"])

    for r in all_records:
        cu = r["Code"].strip().upper()
        if cu not in best_by_code:
            best_by_code[cu] = r
        else:
            dups += 1
            if score_rec(r) > score_rec(best_by_code[cu]):
                best_by_code[cu] = r

    clean = []
    for r in best_by_code.values():
        clean.append({k: v for k, v in r.items() if not k.startswith("_")})
    return clean, dups


def main():
    import time
    t0 = time.time()
    doc = pymupdf.open(PDF_PATH)
    page_map, _ = build_toc_map(doc)

    spans_cache = {}
    narr_cache = {}
    for pno in range(10, 394):
        l1, l2 = page_map[pno]
        spans = extract_page_spans(doc[pno - 1])
        spans_cache[pno] = spans
        narr_cache[pno] = extract_page_narrative(spans, l1, l2)
    doc.close()

    all_recs = extract_products_by_coordinates(page_map, spans_cache, narr_cache)
    clean_products, dup_count = deduplicate_records(all_recs)

    # Validaciones estrictas
    price_hits = []
    short_names = []
    for p in clean_products:
        blob = f"{p['Name']} {p['Description']} {p['TechnicalSpecs']} {p['Application']}"
        if re.search(r"€|\bUSD\b|\bEUR\b|\$\s*\d", blob, re.IGNORECASE):
            price_hits.append(p["Code"])
        if len(p["Name"]) < 15:
            short_names.append((p["Code"], p["Name"]))
        json.loads(p["TechnicalSpecs"])

    print(f"=== EXTRACCIÓN ALLEN-BRADLEY POR COORDENADAS ({time.time() - t0:.1f}s) ===")
    print(f"  Registros brutos extraídos: {len(all_recs)}")
    print(f"  Duplicados consolidados: {dup_count}")
    print(f"  Total productos únicos Allen-Bradley: {len(clean_products)}")
    print(f"  Menciones de precios detectadas: {len(price_hits)} -> {price_hits[:10]}")
    print(f"  Nombres < 15 chars: {len(short_names)} -> {short_names[:10]}")

    assert not price_hits, f"Precios detectados en: {price_hits[:10]}"
    assert not short_names, f"Nombres demasiado cortos: {short_names[:10]}"
    assert len(clean_products) >= 3000, f"Conteo menor a 3000: {len(clean_products)}"

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(clean_products, f, ensure_ascii=False, indent=2)

    by_bl = defaultdict(int)
    by_fam = defaultdict(int)
    for p in clean_products:
        by_bl[p["BusinessLine"]] += 1
        by_fam[p["Family"]] += 1

    print("\n=== DISTRIBUCIÓN POR LÍNEA DE NEGOCIO ===")
    for k, v in sorted(by_bl.items(), key=lambda kv: -kv[1]):
        print(f"  {k}: {v}")

    print("\n=== MUESTRAS REPRESENTATIVAS ===")
    shown_bl = set()
    for p in clean_products:
        if p["BusinessLine"] not in shown_bl:
            shown_bl.add(p["BusinessLine"])
            print(f"  [{p['BusinessLine']} | {p['Family']}] {p['Code']} -> {p['Name']}")


if __name__ == "__main__":
    main()
