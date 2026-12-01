#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Parser, traductor técnico EN->ES y curador del catálogo web oficial de DANFOSS
extraído desde Chrome (`store.danfoss.com/es/es` y `powersource.danfoss.com`).

Lee todos los snapshots del árbol de accesibilidad generados por los subagentes
de navegador en Chrome, extrae cada producto con su SKU, nombre, serie, código de
modelo, especificaciones técnicas y URL de ficha, elimina cualquier posible mención
de precios, verifica 0 colisiones contra las 13 marcas existentes en `agente_ventas.db`
y genera `catalog_danfoss_data.json`.
"""

import glob
import json
import os
import re
import sqlite3
from collections import Counter
from urllib.parse import unquote

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_danfoss_data.json")
LOCAL_DB_PATH = os.path.join(BASE_DIR, "agente_ventas.db")

SNAPSHOT_DIRS = [
    r"C:\Users\lenovo\.gemini\antigravity\brain\f4b86ca7-5728-4fab-bad8-ac94a4780acb\.system_generated\steps",
    r"C:\Users\lenovo\.gemini\antigravity\brain\a5a821d4-6bf7-4e85-916c-72911dd86ea0\.system_generated\steps",
]

PRICE_RE = re.compile(r"[$€]|\b(?:precio|price|usd|mxn|eur)\b", re.IGNORECASE)

# Traducción determinística EN -> ES para títulos/campos de Store & PowerSource
EN_ES_PHRASES = [
    (r"\bHigh pressure pumps\b", "Bombas de alta presión"),
    (r"\bPressure relief valves\b", "Válvulas de alivio de presión"),
    (r"\bClimate Solutions for cooling\b", "Soluciones de Refrigeración y Climatización"),
    (r"\bClimate Solutions for heating\b", "Soluciones de Calefacción y Climatización"),
    (r"\bBrazed Plate Heat Exchangers\b", "Intercambiadores de Calor de Placas Soldadas"),
    (r"\bHeat Exchangers\b", "Intercambiadores de Calor"),
    (r"\bRotary position sensors\b", "Sensores de Posición Rotativos"),
    (r"\bInclination position sensors\b", "Sensores de Posición e Inclinación"),
    (r"\bGas sensor(?:s)?(?: and accessories)?\b", "Sensores de Gas y Accesorios"),
    (r"\bInsertion temperature transmitters\b", "Transmisores de Temperatura de Inserción"),
    (r"\bInsertion temperature sensors\b", "Sensores de Temperatura de Inserción"),
    (r"\bBox temperature sensors\b", "Sensores de Temperatura en Caja"),
    (r"\bCable temperature sensors\b", "Sensores de Temperatura con Cable"),
    (r"\bPressure transmitters?\b", "Transmisores de Presión"),
    (r"\bmTRV room sensors\b", "Cabezales Termostáticos y Sensores de Ambiente mTRV"),
    (r"\bActuators for Globe valves\b", "Actuadores para Válvulas de Asiento"),
    (r"\bOrbital motors?\b", "Motores Hidráulicos Orbitales"),
    (r"\bMOTOR-ORBITAL\b", "Motor Hidráulico Orbital"),
    (r"\bHydraulic motors?\b", "Motores Hidráulicos"),
    (r"\bOpen-circuit(?: high power axial)? piston pumps?\b", "Bombas Hidráulicas de Pistones Axiales Circuito Abierto"),
    (r"\bCompensated directional control valves\b", "Válvulas Hidráulicas Direccionales Proporcionales PVG"),
    (r"\bCartridge valves\b", "Válvulas Hidráulicas de Cartucho"),
    (r"\bHydraulic steering units?\b", "Unidades de Dirección Hidráulica"),
    (r"\bSTEERING UNIT\b", "Unidad de Dirección Hidráulica"),
    (r"\bSOLENOID VALVE\b", "Válvula Solenoide"),
    (r"\bPROPORTIONAL\b", "Proporcional"),
    (r"\bCARTRIDGE\b", "Cartucho"),
    (r"\bRELIEF VALVE\b", "Válvula de Alivio"),
    (r"\bCHECK VALVE\b", "Válvula Antirretorno"),
    (r"\bCOIL\b", "Bobina"),
    (r"\bCONTROLLER\b", "Controlador"),
    (r"\bDISPLAY\b", "Pantalla HMI"),
    (r"\bPUMP\b", "Bomba Hidráulica"),
    (r"\bVALVE\b", "Válvula"),
    (r"\bHOUSING\b", "Cuerpo / Alojamiento"),
    (r"\bSEAL KIT\b", "Kit de Sellos"),
    (r"\bDesalination\b", "Desalinización"),
    (r"\bIndustrial water\b", "Agua Industrial"),
    (r"\bAll ", "Todos los "),
]


def clean_ws(text: str) -> str:
    if not text:
        return ""
    text = text.replace("\u00a0", " ").replace("›", "").strip()
    text = re.sub(r"\s+", " ", text).strip()
    return text


def fix_es_typos_and_translate(text: str) -> str:
    t = clean_ws(text)
    if not t:
        return ""
    t = t.replace("conixión", "conexión").replace("Conixión", "Conexión")
    t = t.replace("Presión estándar", "Presión estándar")
    for pat, rep in EN_ES_PHRASES:
        t = re.sub(pat, rep, t, flags=re.IGNORECASE)
    return clean_ws(t)


def strip_prices(text: str) -> str:
    if not text:
        return ""
    text = re.sub(r"[$€]\s*\d[\d.,]*", "", text)
    text = re.sub(r"\b(?:precio|price|usd|mxn|eur)\s*[:=]?\s*[\d.,]*", "", text, flags=re.IGNORECASE)
    return clean_ws(text.replace("$", "").replace("€", ""))


def classify_business_line_and_family(url: str, page_title: str, prod_name: str, is_powersource: bool):
    u_low = url.lower()
    t_low = f"{page_title} {prod_name}".lower()

    if is_powersource:
        if "plus1" in u_low or "controller" in u_low or "display" in u_low:
            return "Hidráulica y Bombas de Alta Presión", "Controles Electrónicos y HMI PLUS+1"
        if "orbital" in u_low or "motor" in u_low:
            return "Hidráulica y Bombas de Alta Presión", "Motores Hidráulicos Orbitales"
        if "piston-pump" in u_low or "pump" in u_low:
            return "Hidráulica y Bombas de Alta Presión", "Bombas Hidráulicas de Pistones"
        if "steering" in u_low:
            return "Hidráulica y Bombas de Alta Presión", "Unidades de Dirección Hidráulica"
        if "cartridge" in u_low:
            return "Hidráulica y Bombas de Alta Presión", "Válvulas Hidráulicas de Cartucho"
        if "directional-control" in u_low or "pvg" in t_low:
            return "Hidráulica y Bombas de Alta Presión", "Válvulas Proporcionales PVG"
        return "Hidráulica y Bombas de Alta Presión", "Hidráulica Móvil Power Solutions"

    if "high-pressure-pumps" in u_low or "cfh_6000" in u_low or "pah " in t_low or "app " in t_low or "isave" in t_low or "vrh" in t_low:
        return "Hidráulica y Bombas de Alta Presión", "Bombas de Alta Presión y Válvulas"

    if "variadores-de-frecuencia" in u_low or "cfhdrives" in u_low or "vlt" in t_low or "vacon" in t_low or "ic2-micro" in t_low:
        if "arrancadores-suaves" in u_low or "mcd" in t_low:
            return "Accionamientos y Variadores", "Arrancadores Suaves Industriales"
        if "filtros" in u_low or "frenado" in u_low:
            return "Accionamientos y Variadores", "Filtros Armónicos y Resistencias de Frenado"
        if "motorreductores" in u_low:
            return "Accionamientos y Variadores", "Motorreductores Integrados VLT"
        if "descentralizados" in u_low or "fcd" in t_low:
            return "Accionamientos y Variadores", "Variadores Descentralizados"
        if "m%c3%b3dulos" in u_low or "modulos" in u_low or "common-dc" in u_low:
            return "Accionamientos y Variadores", "Módulos de Potencia y Bus DC"
        return "Accionamientos y Variadores", "Variadores de Frecuencia VLT / VACON"

    if "sensing-solutions" in u_low:
        if "cfh_5042" in u_low or "válvulas" in u_low or "valvulas" in u_low or "solenoid" in t_low or "bobina" in t_low:
            return "Automatización de Procesos", "Válvulas Solenoide y Bobinas Industriales"
        if "presostato" in t_low or "termostato" in t_low or "interruptor" in t_low:
            return "Instrumentación de Campo y Medición", "Presostatos y Termostatos Industriales"
        if "temperatura" in u_low or "temperature" in t_low:
            return "Instrumentación de Campo y Medición", "Sensores y Transmisores de Temperatura"
        if "gas" in u_low or "posición" in u_low or "posicion" in u_low or "inclin" in t_low or "rotary" in t_low:
            return "Instrumentación de Campo y Medición", "Sensores de Posición y Detección de Gas"
        return "Instrumentación de Campo y Medición", "Transmisores de Presión Industriales"

    if "climate-solutions-for-cooling" in u_low:
        if "compresor" in t_low or "sh" in t_low[:4] or "mtz" in t_low or "dsh" in t_low:
            return "Refrigeración, Climatización y HVAC", "Compresores Scroll y Alternativos"
        if "optyma" in t_low or "condensadora" in t_low:
            return "Refrigeración, Climatización y HVAC", "Unidades Condensadoras Optyma"
        if "secador" in t_low or "visor" in t_low or "sgp" in t_low or "dml" in t_low or "dcl" in t_low:
            return "Refrigeración, Climatización y HVAC", "Filtros Secadores y Visores de Líquido"
        if "presostato" in t_low or "kp" in t_low or "rt" in t_low:
            return "Refrigeración, Climatización y HVAC", "Presostatos de Refrigeración"
        if "intercambiador" in t_low:
            return "Refrigeración, Climatización y HVAC", "Intercambiadores de Calor de Placas"
        if "control" in t_low or "ak-cc" in t_low or "ekc" in t_low or "erc" in t_low:
            return "Refrigeración, Climatización y HVAC", "Controles Electrónicos de Refrigeración"
        if "transmisor" in t_low or "aks" in t_low:
            return "Refrigeración, Climatización y HVAC", "Sensores y Transmisores HVAC/R"
        return "Refrigeración, Climatización y HVAC", "Válvulas de Expansión, Solenoide y Bola (Cooling)"

    if "climate-solutions-for-heating" in u_low:
        if "actuador" in t_low or "ame" in t_low or "amv" in t_low or "abv" in t_low:
            return "Refrigeración, Climatización y HVAC", "Actuadores para Válvulas HVAC"
        if "ecl" in t_low or "regulador" in t_low or "control" in t_low:
            return "Refrigeración, Climatización y HVAC", "Reguladores Electrónicos de Climatización"
        if "intercambiador" in t_low or "micro plate" in t_low:
            return "Refrigeración, Climatización y HVAC", "Intercambiadores de Calor Micro Plate"
        if "cabezal" in t_low or "termostát" in t_low or "aero" in t_low or "mtrv" in t_low:
            return "Refrigeración, Climatización y HVAC", "Válvulas y Cabezales Termostáticos"
        return "Refrigeración, Climatización y HVAC", "Válvulas de Control y Equilibrado AB-QM / VF"

    return "Instrumentación de Campo y Medición", fix_es_typos_and_translate(page_title) or "Productos Danfoss"


def infer_series(url: str, page_title: str, prod_name: str, extra_lines: list[str]) -> str:
    # Intentar tomar última parte significativa de breadcrumb / título
    title_clean = fix_es_typos_and_translate(page_title.split("|")[0]).strip()
    joined = f"{prod_name} {' '.join(extra_lines)}"
    # Patrones reconocidos Danfoss
    for pat in [
        r"(VLT®?\s+[A-Za-z0-9\-\s]+FC\s*-?\s*\d{2,3})",
        r"(VLT®?\s+Soft\s+Starter\s+MCD\s*\d{3})",
        r"(VLT®?\s+[A-Za-z]+\s+Drive\s+FC\s*-?\s*\d{2,3})",
        r"(VACON®?\s+[A-Za-z0-9\-\s]+)",
        r"(iC2-Micro)",
        r"(AKS\s+\d+[A-Z]?|MBS\s+\d+|DST\s+[A-Z0-9]+)",
        r"(KP\s*\d+[A-Z]?|KPI\s*\d+|RT\s*\d+)",
        r"(EV2\d{2}[A-Z]|EVR\s*\d+|AB-QM|ECL\s+Comfort\s+\d+|ERC\s+\d+)",
        r"(Optyma™?(?:\s+Slim\s+Pack)?)",
        r"(PLUS\+1®?)",
    ]:
        m = re.search(pat, joined + " " + title_clean, re.IGNORECASE)
        if m:
            return clean_ws(m.group(1))[:65]
    # Usar parte final de la URL si es legible
    path_seg = [unquote(s) for s in url.split("/c/")[0].split("/") if s and not s.startswith("http") and s not in ("store.danfoss.com", "es", "products")]
    if path_seg:
        last_seg = fix_es_typos_and_translate(path_seg[-1].replace("-", " "))
        if 3 <= len(last_seg) <= 65:
            return last_seg
    return title_clean[:65] or "Serie Danfoss"


def parse_store_danfoss_snapshot(lines: list[str], root_url: str, page_title: str):
    items = []
    n = len(lines)
    i = 0
    while i < n:
        ln = lines[i]
        m_sku = re.search(r'heading "([^"]+)" level="4"', ln)
        if not m_sku:
            i += 1
            continue
        sku = clean_ws(m_sku.group(1))
        # Confirmar que pertenece a tarjeta de producto buscando link ".../p/<SKU>" en cercanía
        prod_name = ""
        prod_url = f"https://store.danfoss.com/es/es/p/{sku}"
        specs_lines = []

        # Mirar una línea después para link › Nombre
        j = i + 1
        while j < min(n, i + 12):
            l2 = lines[j]
            if 'button "Dónde comprar"' in l2 or 'heading "' in l2 and 'level="4"' in l2:
                break
            m_link = re.search(r'link "([^"]+)"(?: description="([^"]*)")? url="(https://store\.danfoss\.com/es/es/p/[^"]+)"', l2)
            if m_link and not prod_name:
                prod_name = clean_ws(m_link.group(1))
                prod_url = m_link.group(3)
                j += 1
                continue
            m_txt = re.match(r'^\s*uid=[^\s]+\s+"(.+)"\s*$', l2)
            if m_txt:
                val = clean_ws(m_txt.group(1))
                if val and val not in ("Mostrar más", "Mostrar menos") and not PRICE_RE.search(val):
                    specs_lines.append(val)
            j += 1

        if not prod_name:
            # Fallback buscando link /p/ anterior a heading
            for k in range(max(0, i - 4), i):
                m_prev = re.search(r'link "([^"]+)"[^>]*url="(https://store\.danfoss\.com/es/es/p/[^"]+)"', lines[k])
                if m_prev:
                    prod_name = clean_ws(m_prev.group(1))
                    prod_url = m_prev.group(2)
                    break

        if not sku or not prod_name or len(sku) > 32:
            i += 1
            continue

        bl, fam = classify_business_line_and_family(root_url, page_title, prod_name, is_powersource=False)
        ser = infer_series(root_url, page_title, prod_name, specs_lines)
        clean_name = fix_es_typos_and_translate(prod_name)
        if "danfoss" not in clean_name.lower():
            full_name = f"{clean_name} Danfoss ({sku})"
        else:
            full_name = f"{clean_name} ({sku})"
        if len(full_name) > 175:
            full_name = full_name[:172].rsplit(" ", 1)[0] + "..."

        # Parsear specs tipo "Clave: Valor, Clave2: Valor2"
        specs_dict = {}
        extra_text = []
        for sl in specs_lines:
            sl_es = strip_prices(fix_es_typos_and_translate(sl))
            if not sl_es:
                continue
            if sl_es.lower().startswith("código de modelo:") or sl_es.lower().startswith("codigo de modelo:"):
                specs_dict["CodigoModelo"] = sl_es.split(":", 1)[1].strip()
            elif ":" in sl_es and len(sl_es) < 280:
                # Dividir por ", Key: Val" si aplica
                parts = re.split(r",\s*(?=[A-ZÁÉÍÓÚÑa-z][^,:]{2,40}:)", sl_es)
                parsed_any = False
                for p in parts:
                    if ":" in p:
                        k_raw, v_raw = p.split(":", 1)
                        k_clean = re.sub(r"[^A-Za-z0-9ÁÉÍÓÚáéíóúÑñ]+", "", fix_es_typos_and_translate(k_raw).title())
                        if k_clean and v_raw.strip():
                            specs_dict[k_clean[:40]] = v_raw.strip()
                            parsed_any = True
                if not parsed_any:
                    extra_text.append(sl_es)
            else:
                extra_text.append(sl_es)

        specs_dict["FamiliaCatalogo"] = fam
        specs_dict["SerieCatalogo"] = ser
        specs_dict["UrlProducto"] = prod_url

        desc_parts = [f"{clean_name}.", f"Equipo original Danfoss de la línea {fam} ({ser})."]
        if extra_text:
            desc_parts.append(" | ".join(extra_text))
        desc = strip_prices(" ".join(desc_parts))
        if len(desc) > 450:
            desc = desc[:447].rsplit(" ", 1)[0] + "..."

        app = infer_application(bl, fam)
        items.append({
            "Brand": "Danfoss",
            "BusinessLine": bl,
            "Family": fam,
            "Series": ser,
            "Code": sku,
            "Name": strip_prices(full_name),
            "Description": desc,
            "TechnicalSpecs": json.dumps(specs_dict, ensure_ascii=False),
            "Application": app,
            "_richness": len(specs_dict) + len(desc),
        })
        i = j
    return items


def parse_powersource_snapshot(lines: list[str], root_url: str, page_title: str):
    items = []
    n = len(lines)
    i = 0
    while i < n:
        ln = lines[i]
        m_link = re.search(r'link "([^"]+)" url="(https://powersource\.danfoss\.com/products/[^"]*/p/([^"]+))"', ln)
        if not m_link:
            i += 1
            continue
        sku_from_link = clean_ws(m_link.group(1))
        prod_url = m_link.group(2)
        sku = clean_ws(unquote(m_link.group(3))) or sku_from_link

        # Verificar que dentro haya heading "<SKU>" level="2" o que sea el link del SKU
        is_sku_link = False
        if i + 1 < n and f'heading "{sku}' in lines[i + 1] and 'level="2"' in lines[i + 1]:
            is_sku_link = True
        if not is_sku_link or not sku or len(sku) > 32:
            i += 1
            continue

        # Buscar hacia atrás la descripción corta y el título de serie en el link previo con imagen
        short_desc = ""
        series_title = ""
        for k in range(i - 1, max(-1, i - 6), -1):
            m_txt = re.match(r'^\s*uid=[^\s]+\s+"(.+)"\s*$', lines[k])
            if m_txt and not short_desc:
                val = clean_ws(m_txt.group(1))
                if val not in (":", "Model code"):
                    short_desc = val
            m_series = re.search(r'link "([^"]+)" url="https://powersource\.danfoss\.com/products/[^"]*/p/', lines[k])
            if m_series and not series_title:
                series_title = clean_ws(m_series.group(1))
                break

        # Buscar hacia adelante Model code opcional
        model_code = ""
        for k in range(i + 2, min(n, i + 8)):
            if "Where to buy" in lines[k]:
                break
            if '"Model code"' in lines[k] and k + 2 < n:
                m_mc = re.match(r'^\s*uid=[^\s]+\s+"(.+)"\s*$', lines[k + 2])
                if m_mc:
                    model_code = clean_ws(m_mc.group(1))
                break

        bl, fam = classify_business_line_and_family(root_url, page_title, f"{series_title} {short_desc}", is_powersource=True)
        ser = fix_es_typos_and_translate(series_title) or infer_series(root_url, page_title, short_desc, [])
        if len(ser) > 70:
            ser = ser[:67] + "..."

        short_es = fix_es_typos_and_translate(short_desc)
        title_base = short_es or ser or fam
        if "danfoss" not in title_base.lower():
            full_name = f"{title_base} Danfoss ({sku})"
        else:
            full_name = f"{title_base} ({sku})"
        if len(full_name) > 175:
            full_name = full_name[:172].rsplit(" ", 1)[0] + "..."

        specs_dict = {
            "FamiliaCatalogo": fam,
            "SerieCatalogo": ser,
            "UrlProducto": prod_url,
        }
        if model_code:
            specs_dict["CodigoModelo"] = model_code
        if short_es:
            specs_dict["DescripcionTecnica"] = short_es

        desc = strip_prices(
            f"{title_base}. Componente hidráulico/electrónico Danfoss Power Solutions, serie {ser}."
            + (f" Código de modelo: {model_code}." if model_code else "")
        )
        if len(desc) > 450:
            desc = desc[:447].rsplit(" ", 1)[0] + "..."

        items.append({
            "Brand": "Danfoss",
            "BusinessLine": bl,
            "Family": fam,
            "Series": ser,
            "Code": sku,
            "Name": strip_prices(full_name),
            "Description": desc,
            "TechnicalSpecs": json.dumps(specs_dict, ensure_ascii=False),
            "Application": infer_application(bl, fam),
            "_richness": len(specs_dict) + len(desc),
        })
        i += 2
    return items


def infer_application(bl: str, fam: str) -> str:
    if bl == "Accionamientos y Variadores":
        return "Control de velocidad, arranque suave y eficiencia energética de motores eléctricos industriales, bombas, ventiladores y HVAC."
    if bl == "Instrumentación de Campo y Medición":
        return "Monitoreo y control de presión, temperatura, posición o detección de gas en procesos industriales, hidráulicos y de climatización."
    if bl == "Automatización de Procesos":
        return "Control automático de fluidos industriales (agua, aire, vapor, aceite) mediante válvulas solenoide y bobinas de alto desempeño."
    if bl == "Refrigeración, Climatización y HVAC":
        return "Sistemas comerciales e industriales de refrigeración, cadena de frío, climatización HVAC, calefacción hidrónica y bombeo térmico."
    return "Maquinaria móvil, sistemas hidráulicos de potencia, dirección, control PLUS+1 y bombeo de alta presión / ósmosis inversa."


def load_existing_non_danfoss_codes():
    if not os.path.exists(LOCAL_DB_PATH):
        return {}
    conn = sqlite3.connect(LOCAL_DB_PATH)
    cur = conn.cursor()
    cur.execute("SELECT UPPER(Code), Brand FROM ProductsCatalog WHERE Brand != 'Danfoss';")
    res = {r[0]: r[1] for r in cur.fetchall()}
    conn.close()
    return res


def main():
    raw_items = []
    store_files = 0
    ps_files = 0

    for base_dir in SNAPSHOT_DIRS:
        if not os.path.exists(base_dir):
            continue
        for p in sorted(glob.glob(os.path.join(base_dir, "*", "output.txt"))):
            txt = open(p, "r", encoding="utf-8", errors="ignore").read()
            lines = txt.splitlines()
            if not lines:
                continue
            m_root = re.search(r'RootWebArea "([^"]*)" url="([^"]+)"', lines[0])
            if not m_root:
                # Buscar RootWebArea en primeras 5 líneas
                for ln in lines[:5]:
                    m_root = re.search(r'RootWebArea "([^"]*)" url="([^"]+)"', ln)
                    if m_root:
                        break
            if not m_root:
                continue
            page_title, root_url = m_root.group(1), m_root.group(2)

            if "powersource.danfoss.com" in root_url and "/p/" in txt and 'level="2"' in txt:
                parsed = parse_powersource_snapshot(lines, root_url, page_title)
                if parsed:
                    ps_files += 1
                    raw_items.extend(parsed)
            elif "store.danfoss.com" in root_url and 'level="4"' in txt and "/es/es/p/" in txt:
                parsed = parse_store_danfoss_snapshot(lines, root_url, page_title)
                if parsed:
                    store_files += 1
                    raw_items.extend(parsed)

    # Deduplicación conservando ficha más completa
    dedup = {}
    dups = 0
    for it in raw_items:
        cu = it["Code"].upper()
        if cu not in dedup:
            dedup[cu] = it
        else:
            dups += 1
            if it["_richness"] > dedup[cu]["_richness"]:
                dedup[cu] = it

    # Verificar cero colisiones contra otras marcas ya cargadas en BD
    existing_other = load_existing_non_danfoss_codes()
    collisions_resolved = 0
    final_items = []
    seen_final = set()

    for cu, it in dedup.items():
        it.pop("_richness", None)
        orig_code = it["Code"]
        if cu in existing_other:
            specs_d = json.loads(it["TechnicalSpecs"])
            specs_d["CodigoOriginalDanfoss"] = orig_code
            it["TechnicalSpecs"] = json.dumps(specs_d, ensure_ascii=False)
            it["Code"] = f"DANFOSS-{orig_code}"
            collisions_resolved += 1
        fu = it["Code"].upper()
        if fu in seen_final:
            continue
        seen_final.add(fu)
        final_items.append(it)

    price_hits = sum(
        1 for it in final_items
        if PRICE_RE.search(f"{it['Name']} {it['Description']} {it['TechnicalSpecs']} {it['Application']}")
    )
    if price_hits:
        raise RuntimeError(f"Se detectaron {price_hits} menciones de precio en catalog_danfoss_data.json")

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(final_items, f, ensure_ascii=False, indent=2)

    print("[RESUMEN CONSTRUCCIÓN CATÁLOGO DANFOSS]")
    print(f"  Snapshots Store procesados      : {store_files}")
    print(f"  Snapshots PowerSource procesados: {ps_files}")
    print(f"  Registros crudos totales        : {len(raw_items)}")
    print(f"  Duplicados consolidados         : {dups}")
    print(f"  Colisiones resueltas c/otras m. : {collisions_resolved}")
    print(f"  TOTAL ÚNICOS DANFOSS            : {len(final_items)}")
    print(f"  PriceHits                       : {price_hits}")

    print("\n[DISTRIBUCIÓN POR LÍNEA DE NEGOCIO]")
    for bl, c in Counter(x["BusinessLine"] for x in final_items).most_common():
        print(f"  - {bl}: {c}")

    print("\n[TOP 15 FAMILIAS DANFOSS]")
    for fam, c in Counter(x["Family"] for x in final_items).most_common(15):
        print(f"  - {fam}: {c}")

    print("\n[MUESTRA DE 12 PRODUCTOS DANFOSS]")
    step = max(1, len(final_items) // 12)
    for s in final_items[::step][:12]:
        print(f"  [{s['Code']}] ({s['BusinessLine']} / {s['Family']}) -> {s['Name'][:90]}")


if __name__ == "__main__":
    main()
