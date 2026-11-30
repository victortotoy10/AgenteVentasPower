#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Parser, traductor técnico inglés->español y deduplicador del Catálogo Global Belden
(extraído de los 55 snapshots capturados en Chrome sobre https://catalog.belden.com/).

Genera:
1. Respaldo crudo JSON en `Catalogos/belden/belden_raw_catalog.json`
2. Catálogo curado y traducido en `catalog_belden_data.json`

Verifica cero precios, traduce terminología técnica de cables Belden, Hirschmann
y Lumberg Automation, y conserva los enlaces oficiales a las fichas técnicas PDF.
"""

import json
import os
import re
from collections import defaultdict

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
STEPS_BASE = r"C:\Users\lenovo\.gemini\antigravity\brain\4a13e18e-6a72-45b6-b8e8-b83c6d6bff7d\.system_generated\steps"
RAW_BACKUP_PATH = os.path.join(BASE_DIR, "Catalogos", "belden", "belden_raw_catalog.json")
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_belden_data.json")

MANIFEST = [
    ("Wire & Cable", "VFD Cable", ["128", "144", "145"]),
    ("I/O Systems", "I/O Systems", ["146", "155", "156", "157", "158"]),
    ("Termination Tools & Accessories", "Termination Tools & Accessories", ["167", "168", "169"]),
    ("Enterprise Ethernet", "Enterprise Ethernet", ["170"]),
    ("Wire & Cable", "Networking & Data Cable", ["179", "180", "181", "182", "191"]),
    ("Wire & Cable", "Tray Cable", ["192", "193", "194", "203", "204"]),
    ("Wire & Cable", "Electronic Wire & Cable", ["205", "206", "215", "216", "217"]),
    ("Wire & Cable", "Flexible Automation Cable", ["218", "227", "228"]),
    ("Wire & Cable", "Fiber Cable", ["229", "230", "239"]),
    ("Wire & Cable", "Coax & Triax Cable", ["240", "241"]),
    ("Wire & Cable", "Safety, Sound, & Security Cable", ["242", "251"]),
    ("Industrial Networking", "Industrial Networking", ["252", "253", "254", "263", "264", "265"]),
    ("Connectors & Outlets", "Connectors & Outlets", ["266", "275", "276", "277"]),
    ("Assemblies & Cordsets", "Assemblies & Cordsets", ["278", "287", "288"]),
    ("Patch Panels & Components", "Patch Panels & Components", ["289", "290", "304"]),
    ("Racks & Cabinets", "Racks & Cabinets", ["305", "306"]),
]

SUBCAT_ES = {
    "VFD Cable": "Cables para Variadores de Frecuencia (VFD)",
    "I/O Systems": "Sistemas de E/S Remotas e Interfaces Industriales (Lumberg/Belden)",
    "Termination Tools & Accessories": "Herramientas de Terminación, Ponchado y Accesorios",
    "Enterprise Ethernet": "Switches y Puntos de Acceso Ethernet Empresariales",
    "Networking & Data Cable": "Cables de Red y Datos Industriales (DataTuff® / Cat 5e-6A)",
    "Tray Cable": "Cables para Bandeja Portacables, Instrumentación y Termocupla",
    "Electronic Wire & Cable": "Cables Electrónicos, Audio/Control y RS-485",
    "Flexible Automation Cable": "Cables Flexibles para Automatización y Robótica",
    "Fiber Cable": "Cables de Fibra Óptica Industrial",
    "Coax & Triax Cable": "Cables Coaxiales y Triaxiales Industriales",
    "Safety, Sound, & Security Cable": "Cables de Seguridad, Alarma contra Incendios y Audio",
    "Industrial Networking": "Redes Industriales Ethernet, Switches y Wireless (Hirschmann)",
    "Connectors & Outlets": "Conectores Industriales M8/M12, Datos, Fibra y Válvulas",
    "Assemblies & Cordsets": "Cordsets Moldeados, Patch Cords y Latiguillos",
    "Patch Panels & Components": "Paneles de Parcheo (Patch Panels), Casetes y Acopladores",
    "Racks & Cabinets": "Racks, Gabinetes, PDUs y Gestión de Cableado",
}

APPLICATIONS_BY_SUBCAT = {
    "VFD Cable": "Alimentación de motores desde variadores de frecuencia (VFD), mitigación de ruido de alta frecuencia y corrientes parásitas.",
    "I/O Systems": "Adquisición de señales de campo en máquina (IP67), maestros IO-Link, módulos Ethernet/Fieldbus y cajas pasivas de distribución.",
    "Termination Tools & Accessories": "Conectorización en campo, fusión/preparación de fibra óptica, crimpado y etiquetado profesional de cableado.",
    "Enterprise Ethernet": "Conectividad Ethernet e inalámbrica empresarial en oficinas técnicas y cuartos de telecomunicaciones.",
    "Networking & Data Cable": "Redes EtherNet/IP, PROFINET y cableado estructurado Cat 5e/6/6A/7 en ambientes industriales agresivos.",
    "Tray Cable": "Control de procesos, instrumentación analógica/digital 4-20 mA, extensión de termocuplas y tendido en bandejas portacables.",
    "Electronic Wire & Cable": "Comunicación serial RS-485/RS-422/RS-232, automatización, señalización y cableado interno de tableros.",
    "Flexible Automation Cable": "Cadenas portacables, brazos robóticos y aplicaciones industriales con flexión continua.",
    "Fiber Cable": "Enlaces troncales de larga distancia inmunes a interferencia electromagnética (EMI) entre naves, subestaciones y racks.",
    "Coax & Triax Cable": "Transmisión de video HD/SDI, RF, sensores y enlaces coaxiales de alta integridad de señal.",
    "Safety, Sound, & Security Cable": "Sistemas contra incendios (FPLR/FPLP), control de acceso, megafonía, CCTV y alarma industrial.",
    "Industrial Networking": "Redes industriales de misión crítica (Hirschmann HiOS), switches gestionables Riel DIN/Rack, firewalls y enlaces inalámbricos.",
    "Connectors & Outlets": "Terminación en campo para sensores/actuadores M8/M12, conectores de válvulas DIN, RJ45 industriales y fibra óptica.",
    "Assemblies & Cordsets": "Conexión directa Plug & Play de sensores, válvulas, puertos EtherNet/IP y enlaces ópticos preconectorizados.",
    "Patch Panels & Components": "Distribución y parcheo de cobre y fibra óptica de alta densidad en gabinetes de telecomunicaciones y control.",
    "Racks & Cabinets": "Alojamiento seguro de switches, servidores, UPS, patch panels, distribución de energía y contención térmica.",
}


def map_business_line(cat: str, subcat: str) -> str:
    if subcat in {"Industrial Networking", "Enterprise Ethernet", "Networking & Data Cable", "Fiber Cable"}:
        return "Ethernet Industrial y Comunicaciones"
    if subcat == "I/O Systems":
        return "Automatización y E/S Remotas"
    if subcat == "Racks & Cabinets":
        return "Infraestructura de Racks y Distribución de Energía (PDU)"
    if subcat == "Termination Tools & Accessories":
        return "Herramientas de Precisión Profesionales"
    if cat == "Wire & Cable":
        return "Cables Industriales y de Instrumentación"
    return "Instalaciones Eléctricas y Conectividad"


def detect_series(part: str, desc: str, cat: str, subcat: str) -> str:
    d_l = desc.lower()
    if any(k in part.upper() for k in ("BRS", "BAT", "EES", "BOBCAT", "OCTOPUS", "RS20", "RS30", "RS40", "MACH", "GREYHOUND", "SPIDER", "OWL", "EAGLE", "DRAGON", "DRAGON MACH", "MTS")):
        return "Hirschmann® Industrial Networking"
    if "hios" in d_l or "hirschmann" in d_l or subcat == "Industrial Networking":
        return "Hirschmann® / Belden Industrial Networking"
    if subcat == "I/O Systems" or part.upper().startswith(("091", "093", "094", "096", "097", "098", "LION", "ASBS", "SB4", "SB8")):
        return "Lumberg Automation™ I/O"
    if "datatuff" in d_l or subcat == "Networking & Data Cable":
        return "DataTuff® Industrial Ethernet"
    if subcat == "VFD Cable":
        return "Belden® VFD Industrial"
    if subcat == "Tray Cable":
        return "Belden® Tray & Instrumentation"
    if subcat == "Flexible Automation Cable":
        return "Belden® Infinity / Flexible Automation"
    return f"Belden® {SUBCAT_ES[subcat].split('(')[0].strip()}"


def translate_tech_description(desc: str, cat: str, subcat: str) -> str:
    """
    Traduce con precisión términos y abreviaturas estándar de Belden al español técnico,
    preservando códigos de norma (UL, PLTC, ITC, CMG, CMR, CMP, Cat 6A, HiOS, IP67, AWG).
    Evita falsos reemplazos (ej. 'OS' como sistema operativo en switches/software).
    """
    s = desc.strip()
    is_cable = (cat == "Wire & Cable") or ("cordset" in subcat.lower()) or ("cable" in s.lower())

    # 1. Frases largas y expresiones técnicas completas
    phrase_rules = [
        (r"\bSoftware-based WLAN central management solution for large-scale wireless networks, supports high availability set up servers; built and deployed on\b",
         "Solución centralizada de gestión WLAN por software para redes inalámbricas de gran escala con alta disponibilidad, implementada sobre"),
        (r"\bIndustrial Wireless Access Points?\b", "Punto de Acceso Inalámbrico Industrial"),
        (r"\bIndustrial Wireless Client\b", "Cliente Inalámbrico Industrial"),
        (r"\bFlexible Motor Supply Cable\b", "Cable Flexible de Alimentación para Motor"),
        (r"\bWire Dispensing Rack\b", "Rack Dispensador de Cable"),
        (r"\bThermocouple\b", "Termocupla"),
        (r"\bInstrumentation\b", "Instrumentación"),
        (r"\bInst,\s*", "Instrumentación, "),
        (r"\bVFD 300% Gnd\b", "Cable VFD con Tierra 300%"),
        (r"\bhazardous location approval\b", "aprobación para áreas clasificadas"),
        (r"\bhazardous location\b", "área clasificada"),
        (r"\bExtended Line Card for\b", "Tarjeta de línea extendida para"),
        (r"\bpre-assembled passive branch with connection to\b", "derivación pasiva preensamblada con conexión para"),
        (r"\bstandard flat cable system\b", "sistema estándar de cable plano"),
        (r"\bstandard round cable\b", "cable redondo estándar"),
        (r"\bpassive module\b", "módulo pasivo"),
        (r"\bConnection for\b", "Conexión para"),
        (r"\bDouble-Ended Cordset\b", "Cable conectorizado doble extremo (Cordset)"),
        (r"\bSingle-Ended Cordset\b", "Cable conectorizado un extremo (Cordset)"),
        (r"\bPatch Cord\b", "Latiguillo / Patch Cord"),
        (r"\bPatch Panel\b", "Panel de Parcheo (Patch Panel)"),
        (r"\bDIN Rail\b", "Riel DIN"),
        (r"\bRack Mount\b", "Montaje en Rack"),
        (r"\bWall Mount\b", "Montaje en Pared"),
        (r"\bPower Supply\b", "Fuente de Alimentación"),
        (r"\bPower Cable\b", "Cable de Alimentación"),
        (r"\bManaged\b", "Gestionable"),
        (r"\bUnmanaged\b", "No Gestionable"),
        (r"\bSinglemode\b", "Monomodo"),
        (r"\bMultimode\b", "Multimodo"),
        (r"\bArmored\b", "Armado"),
        (r"\bIndoor/Outdoor\b", "Interior/Exterior"),
        (r"\bOutdoor\b", "Exterior"),
        (r"\bIndoor\b", "Interior"),
        (r"\bPlenum\b", "Plenum"),
        (r"\bRiser\b", "Riser"),
        (r"\bShielded\b", "Apantallado"),
        (r"\bUnshielded\b", "Sin apantallar"),
        (r"\bConnectors\b", "Conectores"),
        (r"\bConnector\b", "Conector"),
        (r"\bOutlet\b", "Toma de usuario"),
        (r"\bPorts?\b", "Puertos"),
        (r"\bGround/Drain\b", "Tierra/Drenaje"),
        (r"\bDry/Wet\b", "Seco/Húmedo"),
        (r"\bw/(?=#?\d)", "con "),
        (r"\bw/\b", "con"),
        (r"\bSeries\b", "Serie"),
        (r"\bfor\b", "para"),
        (r"\band\b", "y"),
        (r"\bwith\b", "con"),
    ]
    for pat, repl in phrase_rules:
        s = re.sub(pat, repl, s, flags=re.IGNORECASE)

    # 2. Abreviaturas exclusivas de construcción de conductores/blindajes en cables
    if is_cable:
        cable_rules = [
            (r"\bVFD\b", "Variador de Frecuencia (VFD)"),
            (r"\bIS/OS\b", "Apantallado Individual y General"),
            (r"\bOS\+TC Brd\b", "Apantallado General + Malla de Cobre Estañado"),
            (r"\bOS\b", "Apantallado General"),
            (r"\bStr BC\b", "Cobre Desnudo Multifilar"),
            (r"\bStr TC\b", "Cobre Estañado Multifilar"),
            (r"\bSol BC\b", "Cobre Desnudo Sólido"),
            (r"\bSol TC\b", "Cobre Estañado Sólido"),
            (r"\bTC Ground\b", "Tierra de Cobre Estañado"),
            (r"\bPr\b", "Par(es)"),
            (r"\bCond\b", "Conductores"),
            (r"\bIns\b", "Aislamiento"),
            (r"\bJkt\b", "Cubierta"),
            (r"\bGnd\b", "Tierra"),
            (r"\bBlk\b", "Negro"),
            (r"\bYel\b", "Amarillo"),
            (r"\bBlu\b", "Azul"),
            (r"\bGry\b", "Gris"),
            (r"\bWht\b", "Blanco"),
            (r"\bRed\b", "Rojo"),
            (r"\bGrn\b", "Verde"),
            (r"\bOrg\b", "Naranja"),
        ]
        for pat, repl in cable_rules:
            s = re.sub(pat, repl, s)

    s = re.sub(r"#(\d+)", r"AWG \1", s)
    s = re.sub(r"\s+", " ", s).strip(" ,")
    return s


def extract_specs(part: str, raw_desc: str, cat: str, subcat: str, datasheet: str, is_cfg: bool, lifecycle: str) -> dict:
    specs: dict[str, object] = {
        "CodigoParte": part,
        "CategoriaBelden": cat,
        "Subcategoria": SUBCAT_ES[subcat],
    }
    awg = re.findall(r"#(\d+(?:\+\d+)?)", raw_desc)
    if awg:
        specs["CalibreAWG"] = ", ".join(dict.fromkeys(f"{x} AWG" for x in awg))
    pairs = re.search(r"\b(\d+\s*(?:Pr|C\+G|C|Pair|Pairs|Cond))\b", raw_desc, re.IGNORECASE)
    if pairs:
        specs["ConfiguracionConductores"] = pairs.group(1)
    volt = re.findall(r"\b(\d+(?:-\d+)?\s*(?:V|VAC|VDC|V\s*AC|V\s*DC|kV))\b", raw_desc)
    if volt:
        specs["Voltaje"] = ", ".join(dict.fromkeys(volt[:2]))
    temp = re.search(r"(-?\d+\s*(?:\.\.\.?|-)\s*[+-]?\d+\s*°?\s*C)", raw_desc)
    if temp:
        specs["TemperaturaOperacion"] = temp.group(1)
    norms = re.findall(r"\b(PLTC(?:-ER)?|ITC|TC-ER|WTTC|CMG|CMR|CMP|CMX|CM|FT4|FT6|LSZH|Cat\s*(?:5e|6A|6|7|8)|IP6[5789]K?|HiOS|NEMA\s*\dX?)\b", raw_desc, re.IGNORECASE)
    if norms:
        specs["NormasCertificaciones"] = ", ".join(dict.fromkeys(norms))
    if is_cfg:
        specs["Configurable"] = "Sí (configuración bajo pedido en portal Belden)"
    if lifecycle:
        specs["EstadoCicloVida"] = lifecycle
    if datasheet:
        specs["DatasheetPDF"] = datasheet
    specs["OrigenCatalogo"] = "Belden Global Catalog (catalog.belden.com - Americas)"
    return specs


def parse_snapshot_file(path: str, cat: str, subcat: str) -> list[dict]:
    lines = open(path, encoding="utf-8").read().splitlines()
    items = []
    i = 0
    link_re = re.compile(r'uid=\S+\s+link\s+"([^"]+)"\s+url="(https://catalog\.belden\.com/index\.cfm\?event=(?:pd|config)&p=[^"]+)"')
    desc_re = re.compile(r'uid=\S+\s+"([^"]+)"')
    ds_re = re.compile(r'link\s+"[^"]*Data Sheet[^"]*"\s+url="(https://catalog\.belden\.com/[^"]+)"')

    while i < len(lines):
        m = link_re.search(lines[i])
        if not m:
            i += 1
            continue
        part = m.group(1).strip()
        detail_url = m.group(2).strip()
        # Evitar falsos enlaces del menú, botones de UI (ej. "\ue019 Configure") o paginación
        if (
            re.search(r"[\ue000-\uf8ff]", part)
            or any(btn in part for btn in ("Compare", "Data Sheet", "Add To", "Configure", "Request Sample", "Next", "Previous"))
            or (part.isdigit() and len(part) <= 2)
        ):
            i += 1
            continue

        raw_desc = ""
        lifecycle = ""
        datasheet_url = ""
        is_cfg = "event=config&" in detail_url

        # Leer siguientes 10 líneas de la misma tarjeta
        for j in range(i + 1, min(len(lines), i + 12)):
            lj = lines[j]
            if link_re.search(lj):
                break
            if "event=config&" in lj or '" Configure"' in lj:
                is_cfg = True
            dm_ds = ds_re.search(lj)
            if dm_ds:
                datasheet_url = dm_ds.group(1).strip()
                continue
            dm_txt = desc_re.search(lj)
            if dm_txt:
                txt = dm_txt.group(1).strip()
                if txt in {"Compare", "Add To", ""}:
                    continue
                if txt.startswith("Life Cycle Status:"):
                    lifecycle = txt.replace("Life Cycle Status:", "").strip()
                elif not raw_desc:
                    raw_desc = txt

        items.append({
            "partNumber": part,
            "description": raw_desc,
            "category": cat,
            "subcategory": subcat,
            "detailUrl": detail_url,
            "datasheetUrl": datasheet_url,
            "isConfigurable": is_cfg,
            "lifeCycleStatus": lifecycle,
        })
        i += 1
    return items


def main():
    raw_items = []
    per_subcat = defaultdict(int)
    for cat, subcat, step_ids in MANIFEST:
        for st in step_ids:
            p = os.path.join(STEPS_BASE, st, "output.txt")
            if not os.path.exists(p):
                raise FileNotFoundError(f"Falta snapshot esperado: {p}")
            recs = parse_snapshot_file(p, cat, subcat)
            raw_items.extend(recs)
            per_subcat[subcat] += len(recs)

    os.makedirs(os.path.dirname(RAW_BACKUP_PATH), exist_ok=True)
    with open(RAW_BACKUP_PATH, "w", encoding="utf-8") as f:
        json.dump(raw_items, f, ensure_ascii=False, indent=2)

    # Deduplicación y traducción al español
    seen = {}
    dups = 0
    discontinued_cnt = 0
    for r in raw_items:
        part = r["partNumber"].strip()
        cu = part.upper()
        if cu in seen:
            dups += 1
            continue
        if "discontinued" in r.get("lifeCycleStatus", "").lower():
            discontinued_cnt += 1
        cat = r["category"]
        subcat = r["subcategory"]
        raw_desc = r["description"] or f"Belden {SUBCAT_ES[subcat]} {part}"
        desc_es = translate_tech_description(raw_desc, cat, subcat)
        series = detect_series(part, raw_desc, cat, subcat)
        bline = map_business_line(cat, subcat)
        fam = SUBCAT_ES[subcat]

        name = f"{desc_es} Belden {part}"
        if len(name) > 195:
            name = name[:192].rsplit(" ", 1)[0] + "..."

        lc_note = f" (Estado fabricante: {r['lifeCycleStatus']})." if r.get("lifeCycleStatus") else ""
        full_desc = (
            f"Solución oficial Belden ({series}) de la línea {fam}. "
            f"Especificación técnica: {desc_es}.{lc_note}"
        ).strip()

        specs = extract_specs(
            part, raw_desc, cat, subcat, r.get("datasheetUrl", ""), r.get("isConfigurable", False), r.get("lifeCycleStatus", "")
        )

        seen[cu] = {
            "Brand": "Belden",
            "BusinessLine": bline,
            "Family": fam,
            "Series": series,
            "Code": part,
            "Name": name,
            "Description": full_desc,
            "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
            "Application": APPLICATIONS_BY_SUBCAT[subcat],
            "Status": "Disponible",
        }

    clean_products = list(seen.values())

    # Validación anti-precios y JSON válido
    price_hits = []
    for p in clean_products:
        blob = f"{p['Name']} {p['Description']} {p['TechnicalSpecs']} {p['Application']}"
        if re.search(r"€|\bUSD\b|\bEUR\b|\$\s*\d", blob, re.IGNORECASE):
            price_hits.append(p["Code"])
        json.loads(p["TechnicalSpecs"])

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(clean_products, f, ensure_ascii=False, indent=2)

    print("=== CONSTRUCCIÓN DEL CATÁLOGO BELDEN DESDE 55 SNAPSHOTS ===")
    print(f"  Registros brutos capturados: {len(raw_items)}")
    print(f"  Duplicados consolidados entre categorías: {dups}")
    print(f"  Total productos únicos Belden: {len(clean_products)}")
    print(f"  Marcados Life Cycle Status Discontinued (etiquetados): {discontinued_cnt}")
    print(f"  Menciones de precios detectadas: {len(price_hits)}")
    assert not price_hits, f"Precios detectados en: {price_hits[:10]}"

    print("\n=== CONTEO BRUTO POR SUBCATEGORÍA ===")
    for k, v in per_subcat.items():
        print(f"  {k}: {v}")

    by_bl = defaultdict(int)
    for p in clean_products:
        by_bl[p["BusinessLine"]] += 1
    print("\n=== DISTRIBUCIÓN ÚNICA POR LÍNEA DE NEGOCIO ===")
    for k, v in sorted(by_bl.items(), key=lambda kv: -kv[1]):
        print(f"  {k}: {v}")

    print("\n=== MUESTRAS TRADUCIDAS ===")
    shown = set()
    for p in clean_products:
        if p["BusinessLine"] not in shown:
            shown.add(p["BusinessLine"])
            print(f"  [{p['BusinessLine']}] {p['Code']} -> {p['Name']}")


if __name__ == "__main__":
    main()
