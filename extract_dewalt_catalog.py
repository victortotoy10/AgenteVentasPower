#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor paso a paso y traductor técnico EN->ES para el catálogo oficial de DEWALT
a partir de los 4 PDFs ubicados en `Catalogos/Dewalt/`:
1. DW_Catalogo-2026-web-ES_DMK1.pdf (130 pp., spreads dobles en español, prioridad 1)
2. DeWalt India Catalogue 2022_Final_screen.pdf (100 pp., inglés -> español, prioridad 2)
3. DW_Catalogs_Laser-Levels-and-Measurers-UK.pdf (36 pp., inglés -> español, prioridad 2)
4. DW_Catalogs_TSTAK-UK.pdf (20 pp., inglés -> español, prioridad 2)

Reglas estrictas:
- Un solo proceso `pymupdf` leyendo `page.get_text("dict")` por `spans` y coordenadas
  (sin `page.find_tables()` ni `ProcessPoolExecutor`).
- Descarte absoluto de toda columna y valor de `TARIFA`, `PRECIO`, `€`, `$`, `IVA`, `USD`.
- Deduplicación dando prioridad 1 al catálogo oficial en español 2026 y fusionando
  especificaciones adicionales si un catálogo técnico secundario aporta más detalle.
- Verificación de cero colisiones contra las 14 marcas existentes en `agente_ventas.db`.
"""

import json
import os
import re
import sqlite3
from collections import Counter
import pymupdf

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DW_DIR = os.path.join(BASE_DIR, "Catalogos", "Dewalt")
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_dewalt_data.json")
LOCAL_DB_PATH = os.path.join(BASE_DIR, "agente_ventas.db")

PRICE_TEXT_RE = re.compile(
    r"[$€]|\b(?:precio|tarifa|price|msrp|usd|mxn|eur|iva)\b|\d{1,3}(?:\.\d{3})*,\d{2}\s*€?",
    re.IGNORECASE,
)
AUDIT_PRICE_RE = re.compile(r"[$€]|\b(?:precio|tarifa|price|msrp|usd|mxn|eur|iva)\b", re.IGNORECASE)

# Código de barras EAN-13 (NO usar como SKU)
EAN13_RE = re.compile(r"^\d{12,14}$")

# Códigos DeWalt válidos (incluye herramientas, láser, baterías, TSTAK, accesorios DT/DW/DE/EX, anclajes DFM/AC)
DEWALT_SKU_RE = re.compile(
    r"^(?:"
    r"(?:DC[A-Z0-9]{1,3}|DW[A-Z0-9]{1,4}|D2[0-9]{3,5}|DT[A-Z0-9]{1,4}|DP[A-Z0-9]{1,3}|"
    r"DE[0-9]{3,5}|DM[A-Z0-9]{1,4}|DN[A-Z0-9]{1,4}|DS[A-Z0-9]{1,4}|DX[A-Z0-9]{1,4}|"
    r"DFM[A-Z0-9]*|DFC[A-Z0-9]*|DF[A-Z0-9]{2,4}|EX[A-Z0-9]{2,5}|PB[A-Z0-9]{2,5}|"
    r"FMHT[A-Z0-9]*|STHT[A-Z0-9]*|AC\d{2,4}|P\d{6}|N\d{5,6}|T-\d{3,5}|"
    r"2-\d{5}|1-\d{5}|[A-Z]{2,4}\d{3,5})[-A-Z0-9/.]*"
    r")$",
    re.IGNORECASE,
)

BAD_TOKENS = {
    "REFERENCIA", "CODIGO", "CÓDIGO", "DESCRIPCION", "DESCRIPCIÓN", "POTENCIA",
    "TARIFA", "UNIDADES", "EMBALAJE", "MASTER", "PACK", "ACCESORIOS", "HERRAMIENTAS",
    "DIMENSIONES", "DIAMETRO", "DIÁMETRO", "ESPESOR", "MATERIAL", "LONGITUD",
    "CAJA", "ANCHO", "ALTO", "LARGO", "PESO", "PRECIO", "BARRAS", "IVA",
    "NONE", "VIDEO", "BUY", "NOW", "DEWALT", "TSTAK", "FLEXVOLT", "XR",
    "SPOT", "LINE", "CROSS", "GREEN", "RED", "AUTO", "SELF", "IP54", "IP65",
    "COMPATIBLE", "STANDARD", "BRUSHLESS", "LITHIUM", "BATTERY", "CHARGER",
}

# Diccionario de traducción técnica EN -> ES
EN_ES_TERMS = [
    (r"\bCORDLESS TOOLS\b", "Herramientas Inalámbricas"),
    (r"\bDRILLS & FASTENERS\b", "Taladros y Fijación"),
    (r"\bGRINDERS & METALWORKING\b", "Amoladoras y Metalmecánica"),
    (r"\bSAWS & WOODWORKING\b", "Sierras y Carpintería"),
    (r"\bSDS PLUS HAMMERS\b", "Rotomartillos SDS Plus"),
    (r"\bSDS MAX HAMMERS\b", "Rotomartillos y Demoledores SDS Max"),
    (r"\bTSTAK SYSTEM STORAGE\b", "Sistema de Almacenaje Modular TSTAK"),
    (r"\bIMPACT WRENCH(?:ES)?\b", "Llave de Impacto"),
    (r"\bIMPACT DRIVER(?:S)?\b", "Atornillador de Impacto"),
    (r"\bHAMMER DRILL DRIVER(?:S)?\b", "Taladro Percutor Inalámbrico"),
    (r"\bPERCUSS?SION DRILL(?: DRIVER)?\b", "Taladro Percutor"),
    (r"\bDRILL DRIVER(?:S)?\b", "Taladro Atornillador"),
    (r"\bMAGNETIC DRILL\b", "Taladro Magnético"),
    (r"\bROTARY HAMMER\b", "Rotomartillo"),
    (r"\bDEMOLITION HAMMER\b", "Martillo Demoledor"),
    (r"\bANGLE GRINDER\b", "Amoladora Angular"),
    (r"\bGRINDER\b", "Amoladora / Esmeriladora"),
    (r"\bCIRCULAR SAW\b", "Sierra Circular"),
    (r"\bMITRE SAW\b", "Sierra Ingletadora"),
    (r"\bMITER SAW\b", "Sierra Ingletadora"),
    (r"\bRECIPROCATING SAW\b", "Sierra Sable"),
    (r"\bJIGSAW\b", "Sierra Caladora"),
    (r"\bTABLE SAW\b", "Sierra de Mesa"),
    (r"\bCHOP SAW\b", "Cortadora de Metales"),
    (r"\bCUT OFF SAW\b", "Tronzadora / Cortadora"),
    (r"\bSCREWDRIVER\b", "Atornillador"),
    (r"\bNAILER\b", "Clavadora"),
    (r"\bROUTER\b", "Fresadora / Ruteadora"),
    (r"\bPLANER\b", "Cepilladora"),
    (r"\bRANDOM ORBIT SANDER\b", "Lijadora Roto-Orbital"),
    (r"\bORBITAL SANDER\b", "Lijadora Orbital"),
    (r"\bSANDER\b", "Lijadora"),
    (r"\bPOLISHER\b", "Pulidora"),
    (r"\bBLOWER\b", "Sopladora"),
    (r"\bCHAINSAW\b", "Motosierra"),
    (r"\bHEDGE TRIMMER\b", "Cortasetos"),
    (r"\bSTRING TRIMMER\b", "Desbrozadora"),
    (r"\bMULTI-TOOL\b", "Multiherramienta Oscilante"),
    (r"\bHEAT GUN\b", "Pistola de Calor"),
    (r"\bWORK LIGHT\b", "Lámpara de Trabajo LED"),
    (r"\bCHARGER\b", "Cargador"),
    (r"\bBATTERY PACK\b", "Batería"),
    (r"\bSPOT LASER\b", "Láser de Puntos"),
    (r"\bCROSS LINE LASER\b", "Láser de Líneas Cruzadas"),
    (r"\bMULTI-LINE RED LASER\b", "Láser Multilínea Rojo"),
    (r"\bMULTI-LINE LASER\b", "Láser Multilínea"),
    (r"\bROTARY LASER\b", "Láser Rotativo"),
    (r"\bGREEN LASER\b", "Láser Haz Verde"),
    (r"\bRED LASER\b", "Láser Haz Rojo"),
    (r"\bLASER DISTANCE MEASURER\b", "Distanciómetro Láser"),
    (r"\bDISTANCE MEASURER\b", "Medidor de Distancia Láser"),
    (r"\bAUTO LEVEL PACKAGE\b", "Nivel Óptico Automático (Kit)"),
    (r"\bDETECTOR\b", "Detector / Receptor Láser"),
    (r"\bSINGLE DEEP DRAWER UNIT\b", "Módulo de 1 Cajón Profundo"),
    (r"\bDOUBLE SHALLOW DRAWER UNIT\b", "Módulo de 2 Cajones"),
    (r"\bFLAT TOP\b", "Maletín Tapa Plana"),
    (r"\bLONG HANDLE BOX\b", "Maletín Asa Larga"),
    (r"\bCOMBO BOX\b", "Caja Combinada"),
    (r"\bOPEN TOTE\b", "Caja Abierta Porta-Herramientas"),
    (r"\bCLEAR LID ORGANISER\b", "Organizador Tapa Transparente"),
    (r"\bCONNECT RADIO\b", "Radio Bluetooth y Cargador"),
    (r"\bFOAM INSERT\b", "Espuma Personalizable"),
    (r"\bMOBILE STORAGE CART\b", "Carro Móvil de Almacenaje"),
    (r"\bTROLLEY\b", "Carro de Transporte"),
    (r"\bDEEP TRAY\b", "Bandeja Profunda"),
    (r"\bSHALLOW TRAY\b", "Bandeja Baja"),
    (r"\bTOUGHSYSTEM 2\.0\b", "ToughSystem 2.0"),
    (r"\bBRUSHLESS\b", "Sin Escobillas (Brushless)"),
    (r"\bCORDLESS\b", "Inalámbrico"),
    (r"\bMID TORQUE\b", "Torque Medio"),
    (r"\bHIGH TORQUE\b", "Alto Torque"),
    (r"\bKEYED CHUCK\b", "Portabrocas con Llave"),
    (r"\bKEYLESS CHUCK\b", "Portabrocas sin Llave"),
    (r"\bLithium Ion\b", "Ion de Litio"),
    (r"\bLi-Ion\b", "Ion de Litio"),
    (r"\bSelf Leveling\b", "Autonivelante"),
    (r"\bSelf Levelling\b", "Autonivelante"),
    (r"\bWith Detector\b", "Con Detector"),
    (r"\bCompatible\b", "Compatible"),
    (r"\bPlastic\b", "Plástico de alta resistencia"),
]

SPEC_KEY_ES = {
    "voltage": "Voltaje",
    "battery chemistry": "QuimicaBateria",
    "battery capacity": "CapacidadBateria",
    "max. torque": "ParMaximo",
    "breakaway torque": "ParDespegue",
    "no load speed": "VelocidadSinCarga",
    "impacts per minute": "ImpactosPorMinuto",
    "blows per minute": "ImpactosPorMinuto",
    "impact energy": "EnergiaImpacto",
    "max. bolt diameter": "DiametroMaxPerno",
    "tool holder": "Portaherramienta",
    "power input": "PotenciaEntrada",
    "power output": "PotenciaSalida",
    "capacity": "Capacidad",
    "chuck capacity": "CapacidadMandril",
    "chuck spindle thread size": "RoscaMandril",
    "max. drilling range [masonry]": "CapacidadMaxMamposteria",
    "max. drilling range [steel]": "CapacidadMaxAcero",
    "max. drilling range [wood]": "CapacidadMaxMadera",
    "max. drilling capacity [wood]": "CapacidadMaxMadera",
    "max. drilling capacity [metal]": "CapacidadMaxMetal",
    "max. drilling capacity [concrete]": "CapacidadMaxConcreto",
    "cutter holder": "Portafresa",
    "max. cutting depth with cutters": "ProfundidadMaxCorte",
    "max. cutting diameter with cutters": "DiametroMaxCorte",
    "drill point pressure": "PresionPerforacion",
    "clamping force": "FuerzaSujecionMagnetica",
    "internal dimensions": "DimensionesInternas",
    "dimensions": "Dimensiones",
    "product material": "Material",
    "weight": "Peso",
    "length x height": "LongitudXAltura",
    "beam colour": "ColorHazLaser",
    "spot beams": "PuntosLaser",
    "horizontal beams": "LineasHorizontales",
    "vertical beams": "LineasVerticales",
    "modes": "ModosOperacion",
    "line / spot accuracy": "PrecisionLaser",
    "accuracy per 10m": "PrecisionPor10m",
    "accuracy (1 km double-run levelling)": "PrecisionNivelacion",
    "line range visible": "AlcanceVisible",
    "visibility range": "AlcanceVisible",
    "line range with detector": "AlcanceConDetector",
    "working range": "AlcanceTrabajo",
    "range": "Alcance",
    "detector": "Detector",
    "ip rating": "ProteccionIP",
    "indoor & outdoor use": "UsoInteriorExterior",
    "levelling type": "TipoNivelacion",
    "laser class": "ClaseLaser",
    "number of beams": "NumeroHaces",
    "battery type": "TipoBateria",
    "magnification": "AumentoOptico",
    "viewing angle": "CampoVisual",
    "min. focus": "EnfoqueMinimo",
    "stadia radius": "ConstanteEstadia",
}


def clean_ws(text: str) -> str:
    if not text:
        return ""
    text = (
        text.replace("\ufb01", "fi")
        .replace("\ufb02", "fl")
        .replace("\ufb00", "ff")
        .replace("\u00a0", " ")
        .replace("\u2013", "-")
        .replace("\u2014", "-")
    )
    return re.sub(r"\s+", " ", text).strip()


def translate_en_to_es(text: str) -> str:
    t = clean_ws(text)
    if not t:
        return ""
    for pat, rep in EN_ES_TERMS:
        t = re.sub(pat, rep, t, flags=re.IGNORECASE)
    t = re.sub(r"\band\b", "y", t, flags=re.IGNORECASE)
    t = re.sub(r"\bfor\b", "para", t, flags=re.IGNORECASE)
    t = re.sub(r"\bwith\b", "con", t, flags=re.IGNORECASE)
    return clean_ws(t)


def strip_prices(text: str) -> str:
    if not text:
        return ""
    text = re.sub(r"\d{1,3}(?:\.\d{3})*,\d{2}\s*€", "", text)
    text = re.sub(r"[$€]\s*\d[\d.,]*", "", text)
    text = re.sub(r"\b(?:precio|tarifa|price|msrp|usd|mxn|eur|sin\s*iva|con\s*iva)\b[:=]?\s*[\d.,€$]*", "", text, flags=re.IGNORECASE)
    return clean_ws(text.replace("$", "").replace("€", ""))


def normalize_sku(raw: str) -> str:
    s = clean_ws(raw)
    s = re.sub(r"[\*\†\‡,.;:]+$", "", s)
    s = re.sub(r"^Ref:\s*", "", s, flags=re.IGNORECASE).strip()
    return s


def is_valid_dewalt_sku(code: str) -> bool:
    if not code or len(code) < 4 or len(code) > 26:
        return False
    if " " in code or "$" in code or "€" in code:
        return False
    if EAN13_RE.match(code):
        return False
    up = code.upper()
    if up in BAD_TOKENS:
        return False
    if re.fullmatch(r"\d+(?:[.,xX/-]\d+)*", code):
        return False
    if re.fullmatch(r"\d+(?:\.\d+)?(?:V|W|MM|CM|M|KG|AH|NM|RPM|IPM|BPM|BAR)", up):
        return False
    return bool(DEWALT_SKU_RE.match(up))


def extract_spans(page):
    spans = []
    d = page.get_text("dict")
    for b in d.get("blocks", []):
        if b.get("type") != 0:
            continue
        for l in b.get("lines", []):
            for s in l.get("spans", []):
                txt = clean_ws(s.get("text", ""))
                if not txt:
                    continue
                x0, y0, x1, y1 = s["bbox"]
                spans.append({
                    "x0": float(x0),
                    "y0": float(y0),
                    "x1": float(x1),
                    "y1": float(y1),
                    "xc": (x0 + x1) / 2.0,
                    "size": float(s.get("size", 8.0)),
                    "text": txt,
                })
    spans.sort(key=lambda s: (round(s["y0"], 1), round(s["x0"], 1)))
    return spans


def cluster_by_y(spans, tol=3.0):
    if not spans:
        return []
    ordered = sorted(spans, key=lambda s: (s["y0"], s["x0"]))
    rows = []
    cur = [ordered[0]]
    cur_y = ordered[0]["y0"]
    for sp in ordered[1:]:
        if abs(sp["y0"] - cur_y) <= tol:
            cur.append(sp)
            cur_y = sum(x["y0"] for x in cur) / len(cur)
        else:
            cur.sort(key=lambda x: x["x0"])
            rows.append((cur_y, cur))
            cur = [sp]
            cur_y = sp["y0"]
    if cur:
        cur.sort(key=lambda x: x["x0"])
        rows.append((cur_y, cur))
    return rows


def infer_taxonomy(section_txt: str, title_txt: str, code: str):
    blob = f"{section_txt} {title_txt} {code}".lower()
    up = code.upper()

    if up.startswith(("DWST", "1-70", "1-71", "1-79", "1-80")) or "almacenaje" in section_txt.lower() or (
        ("tstak" in blob or "toughsystem" in blob) and not up.startswith(("DCD", "DCF", "DCG", "DCH", "DCS", "DCK", "D25", "D28", "DWE", "DWD"))
    ):
        return "Almacenaje Modular y Organización", "Cajas, Organizadores y Carros TSTAK / ToughSystem", "TSTAK / ToughSystem DeWalt"

    if (
        "láser" in blob or "laser" in blob or "nivel" in blob or "level" in blob
        or "distanciómetro" in blob or "measurer" in blob or "detector" in blob
        or up.startswith(("DCE0", "DW08", "DW09", "DW03", "DW07"))
    ):
        return "Instrumentos de Medida y Prueba Eléctrica", "Niveles Láser, Ópticos y Medición", "Instrumentos Láser y Medición DeWalt"

    if (
        "accesorios" in section_txt.lower() or "anclaj" in section_txt.lower() or "fijacion" in section_txt.lower()
        or "broca" in blob or "disco" in blob or "hoja de sierra" in blob or "punta" in blob
        or "anclaje" in blob or "viniléster" in blob or "vinelést" in blob
        or up.startswith(("DT", "DFM", "DFC", "AC100", "EX"))
    ):
        if "anclaj" in blob or "fijac" in blob or "viniléster" in blob or up.startswith(("DFM", "DFC", "AC100")):
            return "Accesorios, Consumibles y Fijaciones", "Anclajes Químicos, Mecánicos y Fijaciones", "Fijaciones y Anclajes DeWalt"
        if "disco" in blob or "diamante" in blob or "abrasiv" in blob:
            return "Accesorios, Consumibles y Fijaciones", "Discos de Corte, Desbaste y Diamante", "Accesorios Abrasivos DeWalt"
        if "broca" in blob or "corona" in blob or "cincel" in blob:
            return "Accesorios, Consumibles y Fijaciones", "Brocas HSS / SDS y Cinceles", "Accesorios de Perforación DeWalt"
        return "Accesorios, Consumibles y Fijaciones", "Hojas de Sierra, Puntas y Consumibles", "Accesorios Profesionales DeWalt"

    if "herramienta manual" in section_txt.lower() or up.startswith(("DWHT", "DWMT", "FMHT", "STHT")):
        return "Herramientas de Precisión Profesionales", "Herramienta Manual Profesional", "Herramienta Manual DeWalt"

    # Herramientas Eléctricas e Inalámbricas
    if any(k in blob for k in ("batería", "bateria", "cargador", "flexvolt", "xr 18v")) and up.startswith("DCB"):
        return "Herramientas Eléctricas e Inalámbricas", "Baterías y Cargadores XR / FLEXVOLT", "Plataforma XR / FLEXVOLT DeWalt"
    if any(k in blob for k in ("rotomartillo", "demoledor", "sds", "martillo")) or up.startswith(("DCH", "D25")):
        return "Herramientas Eléctricas e Inalámbricas", "Rotomartillos y Martillos Demoledores", "Martillos SDS Plus / Max DeWalt"
    if any(k in blob for k in ("taladro", "atornillador", "llave de impacto", "impacto")) or up.startswith(("DCD", "DCF", "DWD")):
        return "Herramientas Eléctricas e Inalámbricas", "Taladros, Atornilladores y Llaves de Impacto", "Taladros e Impacto XR DeWalt"
    if any(k in blob for k in ("amoladora", "esmeril", "pulidora", "rectificadora")) or up.startswith(("DCG", "DWE4")):
        return "Herramientas Eléctricas e Inalámbricas", "Amoladoras y Rectificadoras", "Amoladoras DeWalt"
    if any(k in blob for k in ("sierra", "ingletadora", "caladora", "tronzadora")) or up.startswith(("DCS", "DWE5", "DWS")):
        return "Herramientas Eléctricas e Inalámbricas", "Sierras Circulares, Ingletadoras y Caladoras", "Corte y Carpintería DeWalt"
    if "jardín" in blob or "jardin" in blob or "sopladora" in blob or "motosierra" in blob or up.startswith("DCM"):
        return "Herramientas Eléctricas e Inalámbricas", "Herramientas de Jardín y Exteriores", "Jardín XR / FLEXVOLT DeWalt"

    return "Herramientas Eléctricas e Inalámbricas", "Herramientas Eléctricas Profesionales", "Línea Profesional DeWalt"


def infer_application(bl: str, fam: str) -> str:
    if bl == "Herramientas Eléctricas e Inalámbricas":
        return "Perforación, atornillado, corte, desbaste y demolición de uso rudo en construcción, montaje industrial, metalmecánica y mantenimiento."
    if bl == "Instrumentos de Medida y Prueba Eléctrica":
        return "Trazado, alineación, plomada, nivelación de obra y medición de distancias con precisión profesional en interiores y exteriores."
    if bl == "Almacenaje Modular y Organización":
        return "Transporte apilable, organización modular y protección contra polvo/impactos de herramientas y consumibles en obra o taller."
    if bl == "Herramientas de Precisión Profesionales":
        return "Trabajo manual de alta exigencia mecánica, ajuste, corte, medición y ensamble en instalaciones industriales."
    return "Consumibles y fijaciones estructurales de alto rendimiento para perforación, corte, desbaste y anclaje en hormigón, acero y madera."


def parse_es_2026_catalog(pdf_path: str):
    """Parser especializado para DW_Catalogo-2026-web-ES_DMK1.pdf (spreads dobles ES, excluyendo Tarifa/€)."""
    doc = pymupdf.open(pdf_path)
    records = []
    n_pages = len(doc)

    # Empezar desde página 6 (índice 5) donde empiezan las secciones de producto
    for pno in range(5, n_pages):
        page = doc[pno]
        mid_x = page.rect.width / 2.0  # ~595.5
        spans = extract_spans(page)
        if not spans:
            continue

        for half_idx, (hx0, hx1) in enumerate([(0.0, mid_x), (mid_x, page.rect.width)]):
            h_spans = [sp for sp in spans if hx0 <= sp["xc"] < hx1]
            if not h_spans:
                continue

            # Sección top banner (y < 52, sz ~ 8.0)
            sec_cands = [
                sp["text"] for sp in h_spans
                if sp["y0"] < 55 and sp["size"] >= 7.5 and not re.fullmatch(r"\d{1,3}", sp["text"])
            ]
            section_txt = clean_ws(" ".join(sec_cands[:3])) or "HERRAMIENTAS"

            # Buscar encabezados "REFERENCIA" / "Referencia"
            ref_hdrs = [
                sp for sp in h_spans
                if sp["text"].lower() in ("referencia", "referencia:") and sp["size"] <= 8.5
            ]
            if not ref_hdrs:
                continue

            ref_hdrs.sort(key=lambda s: s["y0"])
            # En algunas páginas puede haber encabezados repetidos lado a lado dentro de una misma media página;
            # procesarlos por banda y horizontal si comparten y, o por bandas verticales
            for h_idx, rh in enumerate(ref_hdrs):
                y_hdr = rh["y0"]
                # Límite horizontal si hubiera 2 sub-tablas lado a lado en una misma media página
                same_y_right = [o["x0"] for o in ref_hdrs if abs(o["y0"] - y_hdr) <= 18 and o["x0"] > rh["x0"] + 50]
                same_y_left = [o["x0"] for o in ref_hdrs if abs(o["y0"] - y_hdr) <= 18 and o["x0"] < rh["x0"] - 50]
                tx0 = hx0 + 5.0 if not same_y_left else rh["x0"] - 12.0
                tx1 = hx1 - 5.0 if not same_y_right else min(same_y_right) - 8.0

                y_hdr_top = y_hdr - 14.0
                y_hdr_bot = y_hdr + 11.0
                lower_hdrs = [o["y0"] for o in ref_hdrs if o["y0"] > y_hdr + 20 and tx0 <= o["xc"] <= tx1]
                y_end = min([page.rect.height - 25.0] + lower_hdrs)

                # Obtener columnas del encabezado dentro de [y_hdr_top, y_hdr_bot] y [tx0, tx1]
                hdr_spans = [
                    sp for sp in h_spans
                    if y_hdr_top <= sp["y0"] <= y_hdr_bot
                    and tx0 <= sp["xc"] <= tx1
                    and sp["size"] <= 8.2
                ]
                if not hdr_spans:
                    continue

                # Agrupar columnas por x0
                hdr_spans.sort(key=lambda s: (s["x0"], s["y0"]))
                cols = []
                for sp in hdr_spans:
                    placed = False
                    for c in cols:
                        if abs(sp["x0"] - c["x0"]) <= 20.0:
                            c["texts"].append(sp["text"])
                            c["x0"] = min(c["x0"], sp["x0"])
                            c["x1"] = max(c["x1"], sp["x1"])
                            placed = True
                            break
                    if not placed:
                        cols.append({"x0": sp["x0"], "x1": sp["x1"], "texts": [sp["text"]]})
                cols.sort(key=lambda c: c["x0"])

                ref_ci = None
                col_meta = []
                for ci, c in enumerate(cols):
                    lbl = clean_ws(" ".join(c["texts"]))
                    low = lbl.lower()
                    if "referencia" in low and ref_ci is None:
                        ref_ci = ci
                    # Identificar si es columna de TARIFA / PRECIO para ignorar
                    is_price_col = any(p in low for p in ("tarifa", "precio", "sin iva", "con iva", "pvp", "€"))
                    bx0 = tx0 if ci == 0 else (cols[ci - 1]["x1"] + c["x0"]) / 2.0
                    if ci > 0:
                        bx0 = min(bx0, c["x0"] - 6.0)
                    bx1 = tx1 if ci == len(cols) - 1 else (c["x1"] + cols[ci + 1]["x0"]) / 2.0
                    col_meta.append((bx0, bx1, lbl, is_price_col))

                if ref_ci is None:
                    continue

                # Encontrar título de familia encima del encabezado (o al lado izquierdo en spread tools)
                skip_heading_words = ("características", "aplicaciones", "para usar con", "equipo estándar", "accesorios", "juegos", "nota:")
                fam_cands = [
                    sp for sp in h_spans
                    if 55 <= sp["y0"] < y_hdr + 25
                    and tx0 - 110 <= sp["xc"] <= tx1
                    and sp["size"] >= 9.5
                    and not PRICE_TEXT_RE.search(sp["text"])
                    and not any(w in sp["text"].lower() for w in skip_heading_words)
                ]
                fam_rows = cluster_by_y(fam_cands, tol=4.0)
                cur_family_title = ""
                if fam_rows:
                    cur_family_title = clean_ws(" ".join(s["text"] for s in fam_rows[-1][1]))

                # Leer spans de datos y posibles subtítulos internos
                body_spans = [
                    sp for sp in h_spans
                    if y_hdr_bot < sp["y0"] < y_end
                    and tx0 - 115 <= sp["xc"] <= tx1
                    and not PRICE_TEXT_RE.search(sp["text"])
                ]
                body_rows = cluster_by_y(body_spans, tol=3.0)

                current_item = None

                def flush_item(it):
                    if not it:
                        return
                    code = it["code"]
                    desc_full = strip_prices(clean_ws(" ".join(it["desc_lines"])))
                    fam_ctx = it["family_ctx"] or section_txt
                    bl, fam, ser = infer_taxonomy(section_txt, f"{fam_ctx} {desc_full}", code)

                    specs = {k: v for k, v in it["specs"].items() if v and not AUDIT_PRICE_RE.search(str(v))}
                    spec_dims = [f"{k}: {v}" for k, v in specs.items() if k not in ("CodigoBarrasEAN", "UnidadesPorCaja")]
                    spec_vals_short = [str(v) for k, v in specs.items() if k not in ("CodigoBarrasEAN", "UnidadesPorCaja")]

                    # Construir nombre limpio y conciso
                    name_base = desc_full.split(".")[0].strip() if desc_full else fam_ctx
                    if not desc_full and spec_vals_short:
                        name_base = f"{fam_ctx} ({', '.join(spec_vals_short[:3])})"
                    elif len(name_base) < 12 and fam_ctx:
                        name_base = f"{fam_ctx} - {name_base}"
                    if fam_ctx and fam_ctx.lower() not in name_base.lower() and len(fam_ctx) <= 45:
                        name_base = f"{fam_ctx}: {name_base}"
                    if "dewalt" not in name_base.lower():
                        name_base = f"{name_base} DeWalt ({code})"
                    else:
                        name_base = f"{name_base} ({code})"
                    if len(name_base) > 175:
                        name_base = name_base[:172].rsplit(" ", 1)[0] + "..."

                    specs["CatalogoOrigen"] = f"Catálogo General DeWalt 2026 ES (Pág. {pno + 1})"

                    description = desc_full or f"Producto profesional DeWalt {fam_ctx}."
                    if not desc_full and spec_dims:
                        description += " Especificaciones: " + ", ".join(spec_dims[:5]) + "."
                    if len(description) > 450:
                        description = description[:447].rsplit(" ", 1)[0] + "..."

                    records.append({
                        "Brand": "DeWalt",
                        "BusinessLine": bl,
                        "Family": fam,
                        "Series": ser,
                        "Code": code,
                        "Name": strip_prices(name_base),
                        "Description": strip_prices(description),
                        "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                        "Application": infer_application(bl, fam),
                        "_priority": 1,
                        "_richness": len(specs) * 5 + len(description),
                    })

                for _, r_spans in body_rows:
                    # Detectar subtítulo destacado a la izquierda o dentro de tabla (sz >= 9.5)
                    big_s = [s for s in r_spans if s["size"] >= 9.5]
                    if big_s and len(" ".join(s["text"] for s in big_s)) >= 5:
                        sub_t = clean_ws(" ".join(s["text"] for s in big_s))
                        if not is_valid_dewalt_sku(normalize_sku(sub_t)) and not any(w in sub_t.lower() for w in skip_heading_words):
                            cur_family_title = sub_t[:90]

                    # Extraer celdas de tabla dentro de [tx0, tx1]
                    table_spans = [s for s in r_spans if tx0 <= s["xc"] <= tx1 and s["size"] <= 8.8]
                    if not table_spans:
                        continue

                    cells = [""] * len(col_meta)
                    for sp in table_spans:
                        best_ci = None
                        for ci, (bx0, bx1, _, _) in enumerate(col_meta):
                            if bx0 <= sp["x0"] <= bx1:
                                best_ci = ci
                                break
                        if best_ci is None:
                            best_ci = min(range(len(col_meta)), key=lambda ci: abs(sp["x0"] - cols[ci]["x0"]))
                        if col_meta[best_ci][3]:
                            continue  # Columna TARIFA / PRECIO -> ignorar totalmente
                        cells[best_ci] = clean_ws(cells[best_ci] + " " + sp["text"])

                    raw_ref = normalize_sku(cells[ref_ci])
                    if is_valid_dewalt_sku(raw_ref):
                        flush_item(current_item)
                        specs = {}
                        desc_lines = []
                        for ci, val in enumerate(cells):
                            if ci == ref_ci or not val:
                                continue
                            lbl = col_meta[ci][2]
                            low = lbl.lower()
                            if "código" in low or "barras" in low:
                                if EAN13_RE.match(val):
                                    specs["CodigoBarrasEAN"] = val
                            elif "descrip" in low:
                                desc_lines.append(val)
                            elif "unidad" in low or "master" in low or "pack" in low:
                                specs["UnidadesPorCaja"] = val
                            else:
                                k_norm = re.sub(r"[^A-Za-z0-9ÁÉÍÓÚáéíóúÑñ]+", "", lbl.title()) or "Especificacion"
                                specs[k_norm[:35]] = val
                        current_item = {
                            "code": raw_ref.upper(),
                            "specs": specs,
                            "desc_lines": desc_lines,
                            "family_ctx": cur_family_title,
                        }
                    else:
                        # Continuación multilínea de descripción para el ítem activo
                        if current_item is not None:
                            for ci, val in enumerate(cells):
                                if not val:
                                    continue
                                if "descrip" in col_meta[ci][2].lower():
                                    current_item["desc_lines"].append(val)

                flush_item(current_item)

    doc.close()
    return records


def parse_india_2022_catalog(pdf_path: str):
    """Parser de tarjetas verticales EN->ES para DeWalt India Catalogue 2022_Final_screen.pdf."""
    doc = pymupdf.open(pdf_path)
    records = []

    for pno in range(6, len(doc)):
        page = doc[pno]
        spans = extract_spans(page)
        if not spans:
            continue

        # Banda lateral vertical suele indicar sección (x < 25 o x > 560, sz ~ 14)
        side_secs = [s["text"] for s in spans if (s["x0"] < 25 or s["x0"] > 560) and s["size"] >= 11.0]
        sec_es = translate_en_to_es(" ".join(side_secs)) or "Herramientas Eléctricas"

        # Buscar bloques de producto: SKU en sz >= 11.0 & x0 < 120 seguido de tabla sz ~ 9.0
        rows = cluster_by_y(spans, tol=3.0)
        # Detectar cada aparición de SKU válido con sz >= 10.5
        sku_anchors = []
        for idx, (ry, r) in enumerate(rows):
            if r[0]["x0"] > 150:
                continue
            txt_row = clean_ws(" ".join(s["text"] for s in r))
            if r[0]["size"] >= 10.8 and is_valid_dewalt_sku(normalize_sku(txt_row)):
                sku_anchors.append((idx, ry, normalize_sku(txt_row)))

        for a_i, (r_idx, y_sku, sku) in enumerate(sku_anchors):
            # Buscar título arriba del SKU (dentro de 45pt hacia arriba, sz >= 12.0)
            title_lines = []
            for prev_i in range(max(0, r_idx - 4), r_idx):
                py, pr = rows[prev_i]
                if 5 <= (y_sku - py) <= 45 and pr[0]["x0"] <= 120 and pr[0]["size"] >= 12.0:
                    # Excluir texto lateral
                    pts = [s["text"] for s in pr if 25 <= s["x0"] <= 550]
                    if pts:
                        title_lines.append(" ".join(pts))
            title_es = translate_en_to_es(" ".join(title_lines)) or sec_es

            # Leer tabla de especificaciones debajo del SKU hasta siguiente SKU o "Buy Now"
            next_y = sku_anchors[a_i + 1][1] - 42.0 if a_i + 1 < len(sku_anchors) else 800.0
            specs = {}
            for sub_i in range(r_idx + 1, len(rows)):
                sy, sr = rows[sub_i]
                if sy >= next_y:
                    break
                row_txt = clean_ws(" ".join(s["text"] for s in sr))
                if "buy now" in row_txt.lower():
                    break
                if PRICE_TEXT_RE.search(row_txt):
                    continue
                left = clean_ws(" ".join(s["text"] for s in sr if 25 <= s["x0"] < 170))
                right = clean_ws(" ".join(s["text"] for s in sr if 170 <= s["x0"] < 460))
                if left and right:
                    k_es = SPEC_KEY_ES.get(left.lower(), "")
                    if not k_es:
                        k_es = re.sub(r"[^A-Za-z0-9ÁÉÍÓÚáéíóúÑñ]+", "", translate_en_to_es(left).title())[:35] or "Especificacion"
                    specs[k_es] = translate_en_to_es(right)

            bl, fam, ser = infer_taxonomy(sec_es, title_es, sku)
            full_name = f"{title_es} DeWalt ({sku.upper()})" if "dewalt" not in title_es.lower() else f"{title_es} ({sku.upper()})"
            if len(full_name) > 175:
                full_name = full_name[:172].rsplit(" ", 1)[0] + "..."

            spec_summary = ", ".join(f"{k}: {v}" for k, v in list(specs.items())[:5])
            desc = f"{title_es}. Herramienta profesional DeWalt ({sec_es})."
            if spec_summary:
                desc += f" Especificaciones: {spec_summary}."
            if len(desc) > 450:
                desc = desc[:447].rsplit(" ", 1)[0] + "..."

            specs["CatalogoOrigen"] = f"Catálogo Técnico DeWalt (Pág. {pno + 1})"
            records.append({
                "Brand": "DeWalt",
                "BusinessLine": bl,
                "Family": fam,
                "Series": ser,
                "Code": sku.upper(),
                "Name": strip_prices(full_name),
                "Description": strip_prices(desc),
                "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                "Application": infer_application(bl, fam),
                "_priority": 2,
                "_richness": len(specs) * 5 + len(desc),
            })

    doc.close()
    return records


def parse_laser_uk_catalog(pdf_path: str):
    """Parser EN->ES para DW_Catalogs_Laser-Levels-and-Measurers-UK.pdf (36 pp.)."""
    doc = pymupdf.open(pdf_path)
    records = []

    for pno in range(3, len(doc)):
        page = doc[pno]
        spans = extract_spans(page)
        if not spans:
            continue
        rows = cluster_by_y(spans, tol=3.5)

        # Caso A: Tablas comparativas con fila "SKU Code" (ej. p. 6, etc.)
        sku_row_idx = None
        for idx, (_, r) in enumerate(rows):
            if any("sku code" in s["text"].lower() for s in r):
                sku_row_idx = idx
                break

        if sku_row_idx is not None:
            # Extraer nombres de modelo arriba (y < rows[sku_row_idx][0]) y SKUs en filas cercanas
            skus_found = []
            for r_i in range(sku_row_idx, min(len(rows), sku_row_idx + 3)):
                for sp in rows[r_i][1]:
                    tok = normalize_sku(sp["text"].split()[0])
                    if is_valid_dewalt_sku(tok):
                        skus_found.append((tok.upper(), sp["x0"], sp["text"]))
            # Encabezados de producto arriba
            header_txts = [
                clean_ws(" ".join(s["text"] for s in rows[k][1]))
                for k in range(max(0, sku_row_idx - 4), sku_row_idx)
                if "beam" not in " ".join(s["text"] for s in rows[k][1]).lower()
            ]
            # Tabla de propiedades abajo
            specs_shared = {}
            for k in range(sku_row_idx + 1, len(rows)):
                r = rows[k][1]
                lbl = clean_ws(" ".join(s["text"] for s in r if s["x0"] < 140))
                val = clean_ws(" ".join(s["text"] for s in r if s["x0"] >= 140))
                if lbl and val and not PRICE_TEXT_RE.search(lbl + val):
                    k_es = SPEC_KEY_ES.get(lbl.lower(), re.sub(r"[^A-Za-z0-9]+", "", translate_en_to_es(lbl).title())[:35])
                    if k_es:
                        specs_shared[k_es] = translate_en_to_es(val)

            for sku, sx, raw_lbl in skus_found:
                title_es = translate_en_to_es(raw_lbl if len(raw_lbl) > len(sku) + 2 else " ".join(header_txts[-2:])) or f"Nivel Láser {sku}"
                if "láser" not in title_es.lower() and "medidor" not in title_es.lower():
                    title_es = f"Instrumento Láser DeWalt {title_es}"
                bl, fam, ser = infer_taxonomy("Instrumentos Láser", title_es, sku)
                specs = {**specs_shared, "CatalogoOrigen": f"Catálogo Niveles Láser y Medidores DeWalt (Pág. {pno + 1})"}
                full_name = f"{title_es} DeWalt ({sku})" if "dewalt" not in title_es.lower() else f"{title_es} ({sku})"
                records.append({
                    "Brand": "DeWalt",
                    "BusinessLine": bl,
                    "Family": fam,
                    "Series": ser,
                    "Code": sku,
                    "Name": strip_prices(full_name[:175]),
                    "Description": strip_prices(f"{title_es}. Equipo de nivelación y medición láser profesional DeWalt."),
                    "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                    "Application": infer_application(bl, fam),
                    "_priority": 2,
                    "_richness": len(specs) * 5 + 40,
                })
            continue

        # Caso B: Página individual de producto (sz >= 15 en y < 90 + tabla clave-valor + "Available in the following SKUs")
        top_big = [s for s in spans if s["y0"] < 95 and s["size"] >= 14.5]
        if not top_big:
            continue
        top_title = clean_ws(" ".join(s["text"] for s in sorted(top_big, key=lambda x: (x["y0"], x["x0"]))))
        # Unir si PyMuPDF partió "DW" + "083K"
        top_title = re.sub(r"\b(DW|DCE)\s+(\d{2,4}[A-Z0-9]*)", r"\1\2", top_title)
        title_es = translate_en_to_es(top_title)

        # Encontrar todos los SKUs válidos en título y línea "Available in the following SKUs"
        page_skus = []
        for s in spans:
            if s["y0"] < 95 or s["y0"] > 480:
                for tok in re.split(r"[\s,/]+", s["text"]):
                    nt = normalize_sku(tok)
                    if is_valid_dewalt_sku(nt) and nt.upper() not in page_skus:
                        page_skus.append(nt.upper())

        if not page_skus:
            continue

        para_txts = [
            clean_ws(" ".join(s["text"] for s in r))
            for _, r in rows
            if 280 <= r[0]["y0"] <= 395 and 9.5 <= r[0]["size"] <= 13.0
        ]
        desc_es = translate_en_to_es(" ".join(para_txts))
        specs = {"CatalogoOrigen": f"Catálogo Niveles Láser y Medidores DeWalt (Pág. {pno + 1})"}
        for _, r in rows:
            if r[0]["y0"] >= 390 and 7.5 <= r[0]["size"] <= 9.2:
                k_raw = clean_ws(" ".join(s["text"] for s in r if s["x0"] < 140))
                v_raw = clean_ws(" ".join(s["text"] for s in r if 140 <= s["x0"] < 280))
                if k_raw and v_raw and "available in" not in k_raw.lower():
                    k_es = SPEC_KEY_ES.get(k_raw.lower(), re.sub(r"[^A-Za-z0-9]+", "", translate_en_to_es(k_raw).title())[:35])
                    if k_es:
                        specs[k_es] = translate_en_to_es(v_raw)

        for sku in page_skus:
            bl, fam, ser = infer_taxonomy("Instrumentos Láser", title_es, sku)
            full_name = f"{title_es} DeWalt ({sku})" if "dewalt" not in title_es.lower() else f"{title_es} ({sku})"
            full_desc = desc_es or f"{title_es}. Instrumento profesional de medición y nivelación láser DeWalt."
            records.append({
                "Brand": "DeWalt",
                "BusinessLine": bl,
                "Family": fam,
                "Series": ser,
                "Code": sku,
                "Name": strip_prices(full_name[:175]),
                "Description": strip_prices(full_desc[:450]),
                "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                "Application": infer_application(bl, fam),
                "_priority": 2,
                "_richness": len(specs) * 5 + len(full_desc),
            })

    doc.close()
    return records


def parse_tstak_uk_catalog(pdf_path: str):
    """Parser EN->ES para DW_Catalogs_TSTAK-UK.pdf (20 pp.)."""
    doc = pymupdf.open(pdf_path)
    records = []

    for pno in range(2, len(doc)):
        page = doc[pno]
        spans = extract_spans(page)
        if not spans:
            continue
        ref_spans = [s for s in spans if "ref:" in s["text"].lower()]
        if not ref_spans:
            continue

        title_spans = [s for s in spans if 55 <= s["y0"] <= 102 and 11.5 <= s["size"] <= 20.0]
        raw_title = clean_ws(" ".join(s["text"] for s in sorted(title_spans, key=lambda x: (x["y0"], x["x0"]))))
        title_es = translate_en_to_es(raw_title.replace("®", "")) or "Módulo TSTAK DeWalt"

        bullets = [
            s["text"].lstrip("• ").strip()
            for s in spans
            if 108 <= s["y0"] <= 330 and 7.2 <= s["size"] <= 9.2
            and not s["text"].lower().startswith("ref:")
        ]
        desc_es = translate_en_to_es(" ".join(bullets))

        # Extraer Ref(s), soportando variantes con barra ej. DWST1-81078/9/80
        skus = []
        for rs in ref_spans:
            raw_ref = re.sub(r"^Ref:\s*", "", rs["text"], flags=re.IGNORECASE).strip()
            if "/" in raw_ref:
                parts = raw_ref.split("/")
                base = parts[0].strip()
                if is_valid_dewalt_sku(base):
                    skus.append(base.upper())
                for tail in parts[1:]:
                    tail = tail.strip()
                    if tail.isdigit() and len(tail) < len(base):
                        expanded = base[:-len(tail)] + tail
                        if is_valid_dewalt_sku(expanded):
                            skus.append(expanded.upper())
            else:
                tok = normalize_sku(raw_ref)
                if is_valid_dewalt_sku(tok):
                    skus.append(tok.upper())

        for sku in skus:
            bl, fam, ser = infer_taxonomy("ALMACENAJE TSTAK", title_es, sku)
            full_name = f"{title_es} DeWalt ({sku})" if "dewalt" not in title_es.lower() else f"{title_es} ({sku})"
            specs = {
                "Sistema": "TSTAK Modular Apilable",
                "CatalogoOrigen": f"Catálogo Sistema Modular TSTAK DeWalt (Pág. {pno + 1})",
            }
            records.append({
                "Brand": "DeWalt",
                "BusinessLine": bl,
                "Family": fam,
                "Series": ser,
                "Code": sku,
                "Name": strip_prices(full_name[:175]),
                "Description": strip_prices((desc_es or title_es)[:450]),
                "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                "Application": infer_application(bl, fam),
                "_priority": 2,
                "_richness": len(specs) * 5 + len(desc_es),
            })

    doc.close()
    return records


def load_existing_non_dewalt_codes():
    if not os.path.exists(LOCAL_DB_PATH):
        return {}
    conn = sqlite3.connect(LOCAL_DB_PATH)
    cur = conn.cursor()
    cur.execute("SELECT UPPER(Code), Brand FROM ProductsCatalog WHERE Brand != 'DeWalt';")
    res = {r[0]: r[1] for r in cur.fetchall()}
    conn.close()
    return res


def main():
    es_pdf = os.path.join(DW_DIR, "DW_Catalogo-2026-web-ES_DMK1.pdf")
    in_pdf = os.path.join(DW_DIR, "DeWalt India Catalogue 2022_Final_screen.pdf")
    laser_pdf = os.path.join(DW_DIR, "DW_Catalogs_Laser-Levels-and-Measurers-UK.pdf")
    tstak_pdf = os.path.join(DW_DIR, "DW_Catalogs_TSTAK-UK.pdf")

    print("[FASE 1] Extrayendo los 4 PDFs de Catalogos/Dewalt/ ...", flush=True)
    r_es = parse_es_2026_catalog(es_pdf)
    print(f"  - DW_Catalogo-2026-web-ES_DMK1.pdf: {len(r_es)} crudos", flush=True)
    r_in = parse_india_2022_catalog(in_pdf)
    print(f"  - DeWalt India Catalogue 2022_Final_screen.pdf: {len(r_in)} crudos", flush=True)
    r_ls = parse_laser_uk_catalog(laser_pdf)
    print(f"  - DW_Catalogs_Laser-Levels-and-Measurers-UK.pdf: {len(r_ls)} crudos", flush=True)
    r_ts = parse_tstak_uk_catalog(tstak_pdf)
    print(f"  - DW_Catalogs_TSTAK-UK.pdf: {len(r_ts)} crudos", flush=True)

    all_raw = r_es + r_in + r_ls + r_ts
    dedup = {}
    dups = 0
    for rec in all_raw:
        cu = rec["Code"].strip().upper()
        if cu not in dedup:
            dedup[cu] = rec
        else:
            dups += 1
            prev = dedup[cu]
            if rec["_priority"] < prev["_priority"]:
                dedup[cu] = rec
            elif rec["_priority"] == prev["_priority"] and rec["_richness"] > prev["_richness"]:
                dedup[cu] = rec

    existing_other = load_existing_non_dewalt_codes()
    collisions_resolved = 0
    final_items = []
    seen_final = set()

    for cu, rec in dedup.items():
        rec.pop("_priority", None)
        rec.pop("_richness", None)
        orig_code = rec["Code"]
        if cu in existing_other:
            specs_d = json.loads(rec["TechnicalSpecs"])
            specs_d["CodigoOriginalDeWalt"] = orig_code
            rec["TechnicalSpecs"] = json.dumps(specs_d, ensure_ascii=False)
            rec["Code"] = f"DEWALT-{orig_code}"
            collisions_resolved += 1
        fu = rec["Code"].upper()
        if fu in seen_final:
            continue
        seen_final.add(fu)
        final_items.append(rec)

    price_hits = 0
    for it in final_items:
        blob = f"{it['Family']} {it['Series']} {it['Name']} {it['Description']} {it['TechnicalSpecs']} {it['Application']}"
        if AUDIT_PRICE_RE.search(blob):
            price_hits += 1

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(final_items, f, ensure_ascii=False, indent=2)

    print("\n[RESUMEN EXTRACCIÓN DEWALT]")
    print(f"  Total crudo combinado : {len(all_raw)}")
    print(f"  Duplicados fusionados : {dups}")
    print(f"  Colisiones resueltas  : {collisions_resolved}")
    print(f"  TOTAL ÚNICOS DEWALT   : {len(final_items)}")
    print(f"  PriceHits             : {price_hits}")

    print("\n[DISTRIBUCIÓN POR LÍNEA DE NEGOCIO]")
    for bl, c in Counter(x["BusinessLine"] for x in final_items).most_common():
        print(f"  - {bl}: {c}")

    print("\n[DISTRIBUCIÓN POR FAMILIA]")
    for fam, c in Counter(x["Family"] for x in final_items).most_common(15):
        print(f"  - {fam}: {c}")

    print("\n[MUESTRA DE 12 PRODUCTOS DEWALT]")
    step = max(1, len(final_items) // 12)
    for s in final_items[::step][:12]:
        print(f"  [{s['Code']}] ({s['BusinessLine']} / {s['Family']}) -> {s['Name'][:95]}")


if __name__ == "__main__":
    main()
