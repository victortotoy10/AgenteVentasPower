#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor integral de alta cobertura y curador técnico en español para el catálogo
oficial de BRADY a partir de los 7 PDFs ubicados en `Catalogos/brady/`.

Estrategia técnica (sin `page.find_tables()` ni `ProcessPoolExecutor`):
1. Procesa primero los 6 catálogos nativos en español y al final el catálogo en inglés
   (`Product_ Wire_ Cable & Industrial Identification Catalog.pdf`), para que ante un mismo
   código SKU prevalezca la ficha técnica nativa en español.
2. Usa `pymupdf` (`page.get_text("dict")`) en un único proceso leyendo `spans` con
   coordenadas exactas `(x0, y0, x1, y1)`:
   - Detecta dinámicamente tablas con encabezados (`No. de catálogo`, `Catalog #`,
     `Part Number`), incluso múltiples tablas paralelas o escalonadas en la misma página.
   - Detecta subtablas matriciales especializadas:
     * Matriz de Candados LOTO (`Color | Llaves diferentes 1/Pqt, 6/Pqt | Llaves iguales...`)
     * Rejillas de Señalamientos MRO (`Código + Medida + Material B-xxx`)
     * Matrices de Letras/Números por color (`Negro | Blanco | Rojo | Verde | Azul | Amarillo`)
     * Matrices de Rollos / Cintas por medida (`4.000"x100'`, `1" x 30 yds`, etc.)
     * Tarjetas preimpresas (`TMXM-*`, `WM-*`, etc.)
3. Limpia encabezados decorativos corruptos (gibberish de fuentes codificadas) y traduce
   determinísticamente al español técnico todo contenido proveniente del catálogo en inglés.
4. Descarta estrictamente cualquier precio o indicador de costo (`$`, `$$`, `$$$`, USD, MXN).
5. Verifica colisiones contra códigos ya existentes de otras marcas en `agente_ventas.db`
   (solo lectura) y resuelve cualquier coincidencia numérica segura sin perder SKUs.
"""

import json
import os
import re
import sqlite3
from collections import Counter, defaultdict
import pymupdf

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
BRADY_DIR = os.path.join(BASE_DIR, "Catalogos", "brady")
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_brady_data.json")
LOCAL_DB_PATH = os.path.join(BASE_DIR, "agente_ventas.db")

# Orden intencional: 6 PDFs en español primero, 1 PDF en inglés al final
PDF_CONFIGS = [
    {
        "filename": "Folleto de candados de seguridad Brady.pdf",
        "lang": "es",
        "default_bl": "Seguridad Industrial y Máquinas",
        "source_label": "Folleto Candados de Seguridad LOTO Brady",
        "page_start": 0,
        "page_end": None,
        "mode": "padlocks",
    },
    {
        "filename": "Folleto de la impresora de etiquetas BBP85.pdf",
        "lang": "es",
        "default_bl": "Sistemas de Marcado y Señalización",
        "source_label": "Folleto Impresora BBP85 Brady",
        "page_start": 0,
        "page_end": None,
        "mode": "standard",
    },
    {
        "filename": "Folleto de la Impresora de etiquetas M511.pdf",
        "lang": "es",
        "default_bl": "Sistemas de Marcado y Señalización",
        "source_label": "Folleto Impresora Portátil M511 Brady",
        "page_start": 0,
        "page_end": None,
        "mode": "standard",
    },
    {
        "filename": "Folleto de la Impresora de señales y etiquetas multicolor & cut S3700.pdf",
        "lang": "es",
        "default_bl": "Sistemas de Marcado y Señalización",
        "source_label": "Folleto Impresora Multicolor & Cut S3700 Brady",
        "page_start": 0,
        "page_end": None,
        "mode": "standard",
    },
    {
        "filename": "out1908951.pdf",
        "lang": "es",
        "default_bl": "Control de Derrames y Absorbentes Industriales (SPC)",
        "source_label": "Catálogo Brady SPC Absorbentes y Contención de Derrames",
        "page_start": 4,
        "page_end": 77,
        "mode": "spc",
    },
    {
        "filename": "Identifcación de seguridad_ instalaciones y equipo.pdf",
        "lang": "es",
        "default_bl": "Sistemas de Marcado y Señalización",
        "source_label": "Catálogo Seguridad, Instalaciones y Equipo Brady LATAM",
        "page_start": 19,
        "page_end": 205,  # excluir índices finales 206-209
        "mode": "mro_es",
    },
    {
        "filename": "Product_ Wire_ Cable & Industrial Identification Catalog.pdf",
        "lang": "en",
        "default_bl": "Sistemas de Marcado y Señalización",
        "source_label": "Catálogo Identificación Industrial, Cables y Alambres Brady",
        "page_start": 23,
        "page_end": 264,  # excluir Master Material Index y Part Number Index (265-328)
        "mode": "wire_en",
    },
]

# Reglas de limpieza de texto / gibberish / precios
GIBBERISH_CHARS_RE = re.compile(r"[¶†ØÆûê¢£ß¨±¿¡¬¦¥¤§]{2,}|[ëØÆ†¢£ßûê]{3,}|[\x00-\x1f]")
WEIRD_FONT_SEQ_RE = re.compile(r'(?:c°ë|ñëÆ|¢•í|”"ê|¶†Ø|†èí|ëÆé)')
PRICE_RE = re.compile(r"[$€]|\b(?:precio|price|usd|mxn|eur|costo)\b", re.IGNORECASE)

SIZE_ONLY_RE = re.compile(
    r"^\d+(?:[.,/]\d+)?\s*(?:x|\")\s*\d*|^[-+]?\d+(?:[.,]\d+)?$|"
    r"^(?:fig(?:ura)?\.?\s*\d+[a-z]?|diagram|diagrama|page|página)$",
    re.IGNORECASE,
)

# Material B-number standalone NO es un SKU (ej. B-595, B-427, B-342),
# a diferencia de B30-..., B33-..., B85-...
B_MATERIAL_ONLY_RE = re.compile(r"^B-\d{3,4}[A-Z]?$", re.IGNORECASE)

# Palabras no válidas como código SKU
BAD_CODE_WORDS = {
    "COLOR", "MATERIAL", "MEDIDA", "TAMAÑO", "SIZE", "CANT", "CANTIDAD", "QTY",
    "DESCRIPTION", "DESCRIPCIÓN", "DESCRIPCION", "LEYENDA", "LEGEND", "CATALOG",
    "CATÁLOGO", "CATALOGO", "PART", "NUMBER", "NO.", "FIGURA", "FIGURE", "FIG.",
    "DIAGRAM", "DIAGRAMA", "ANCHO", "ALTO", "LONGITUD", "RIBBON", "ETIQUETAS",
    "ROLLO", "ROLLOS", "PAQUETE", "PAQUETES", "BLANCO", "NEGRO", "AMARILLO",
    "ROJO", "AZUL", "VERDE", "NARANJA", "GRIS", "PLATEADO", "TRANSPARENTE",
    "BRILLANTE", "MATE", "VINILO", "POLIÉSTER", "POLIESTER", "NAYLON", "NYLON",
    "PAPEL", "PLÁSTICO", "PLASTICO", "ALUMINIO", "ACERO", "CONTINUOUS", "CONTINUO",
    "PERFORADO", "PERFORATED", "STANDARD", "ESTÁNDAR", "ESTANDAR", "NONE", "N/A",
    "SÍ", "SI", "NO", "YES", "OR", "AND", "DE", "EN", "CON", "PARA", "POR",
    "ROLL", "PKG", "PACKAGE", "PACK", "CARD", "CARDS", "EACH", "FT", "IN", "MM",
    "WHITE", "YELLOW", "BLACK", "CLEAR", "SILVER", "RED", "BLUE", "GREEN",
    "ORANGE", "GRAY", "GREY", "GLOSS", "MATTE", "POLYESTER", "VINYL", "POLYIMIDE",
    "PAPER", "POLYPROPYLENE", "THT", "M4", "M5", "M21", "BMP", "BBP",
}

# Patrón para códigos Brady alfanuméricos
ALPHA_SKU_RE = re.compile(
    r"^(?:"
    r"(?:M\d{1,3}C?|B\d{1,3}C?|BM\d{1,2}|BMP\d{2}|BBP\d{2}|S\d{4}|I\d{4}|"
    r"THT\w*|PSPT\w*|PTL\w*|TMXM|WML?|R\d{2}|BWS|SPC|B85|B30|B33|"
    r"SKA|SKO|SKH|SKM|ENV|UXT|GP|MXO|SXT|BPO|TM|SC|SW|ST|SR|SF|SY|SH|SL|SP|"
    r"AW|PW|TW|BW|RW|CB|CN|CT|DK|DS|EB|EC|EP|FF|FP|FT|HB|HC|HL|HP|HT|HV|"
    r"JH|JM|JP|JS|KB|KC|KL|KP|KS|KT|LC|LD|LF|LK|LL|LM|LP|LR|LS|LT|LV|LW|"
    r"MC|MD|MF|MG|MK|ML|MP|MR|MS|MT|MV|MW|MX|NB|NC|ND|NF|NP|NR|NS|NT|NW|"
    r"PB|PC|PD|PF|PG|PH|PK|PL|PM|PN|PO|PP|PR|PS|PT|PV|PX|RA|RB|RC|RD|RF|"
    r"RG|RH|RK|RL|RM|RN|RP|RR|RS|RT|RV|RW|SA|SB|SD|SE|SG|SI|SJ|SK|SM|SN|"
    r"SO|SQ|SS|SU|SV|TA|TB|TC|TD|TE|TF|TG|TH|TI|TK|TL|TN|TO|TP|TR|TS|TT|TU|TV|TX|TY|"
    r"UP|UV|VA|VB|VC|VD|VE|VF|VG|VH|VL|VP|VR|VS|VT|VV|WA|WB|WC|WD|WE|WF|WG|WH|WI|WK|"
    r"WL|WN|WO|WP|WR|WS|WT|WU|WV|WW|WX|WY|WZ|XP|XT|Y\d|Z\d)"
    r"[-A-Z0-9/.]*|"
    r"[A-Z]{1,6}\d{1,5}[-A-Z0-9/.]*|"
    r"\d{1,4}[A-Z]{1,4}[-A-Z0-9/.]*"
    r")$"
)

# Traducciones técnicas determinísticas EN -> ES para Product_ Wire_ Cable & Industrial Identification
EN_TO_ES_EXACT = {
    "white": "Blanco",
    "yellow": "Amarillo",
    "black": "Negro",
    "clear": "Transparente",
    "silver": "Plateado",
    "red": "Rojo",
    "blue": "Azul",
    "green": "Verde",
    "orange": "Naranja",
    "gray": "Gris",
    "grey": "Gris",
    "violet": "Violeta",
    "purple": "Morado",
    "brown": "Café",
    "pink": "Rosa",
    "tan": "Beige",
    "gold": "Dorado",
    "amber": "Ámbar",
    "light gray": "Gris claro",
    "dark gray": "Gris oscuro",
    "matte": "Mate",
    "gloss": "Brillante",
    "glossy": "Brillante",
    "semi-gloss": "Semibrillante",
    "satin": "Satinado",
    "clear/white": "Transparente/Blanco",
    "clear/yellow": "Transparente/Amarillo",
    "black on white": "Negro sobre Blanco",
    "black on yellow": "Negro sobre Amarillo",
    "white on black": "Blanco sobre Negro",
    "white on blue": "Blanco sobre Azul",
    "white on red": "Blanco sobre Rojo",
    "white on green": "Blanco sobre Verde",
    "black on clear": "Negro sobre Transparente",
    "black on orange": "Negro sobre Naranja",
    "black on red": "Negro sobre Rojo",
    "black on silver": "Negro sobre Plateado",
    "yes": "Sí",
    "no": "No",
    "continuous": "Continuo",
    "die-cut": "Precortado",
    "perforated": "Perforado",
    "non-adhesive": "No adhesivo",
}

EN_TO_ES_PHRASES = [
    (r"\bSelf-Laminating Vinyl\b", "Vinilo Autolaminable"),
    (r"\bSelf-Laminating Polyester\b", "Poliéster Autolaminable"),
    (r"\bSelf-Laminating\b", "Autolaminable"),
    (r"\bHeat-Shrink(?:able)? Polyolefin\b", "Poliolefina Termocontraíble"),
    (r"\bPolyolefin\b", "Poliolefina"),
    (r"\bMetallized Polyester\b", "Poliéster Metalizado"),
    (r"\bStatic Dissipative Polyimide\b", "Poliimida Disipativa de Estática ESD"),
    (r"\bPolyimide\b", "Poliimida"),
    (r"\bPolyester\b", "Poliéster"),
    (r"\bNylon Cloth\b", "Tela de Nylon"),
    (r"\bVinyl Cloth\b", "Tela de Vinilo"),
    (r"\bVinyl Film\b", "Película de Vinilo"),
    (r"\bVinyl\b", "Vinilo"),
    (r"\bPolypropylene\b", "Polipropileno"),
    (r"\bPolyethylene\b", "Polietileno"),
    (r"\bThermometer\b", "Termómetro"),
    (r"\bTemperature-Indicating\b", "Indicadoras de Temperatura"),
    (r"\bLow Profile\b", "Bajo Perfil"),
    (r"\bFlame Retardant\b", "Retardante de Flama"),
    (r"\bZero Halogen\b", "Libre de Halógenos"),
    (r"\bTamper-Indicating\b", "Evidencia de Manipulación"),
    (r"\bTamper-Evident\b", "Seguridad Evidencia de Manipulación"),
    (r"\bTamper-Resistant\b", "Resistente a Manipulación"),
    (r"\bThermal Transfer(?: Printable)?\b", "Transferencia Térmica"),
    (r"\bPrint Ribbons?\b", "Ribbons de Impresión"),
    (r"\bRibbon\b", "Ribbon"),
    (r"\bWire Marker Cards?\b", "Tarjetas Marcadoras de Cables"),
    (r"\bWire & Cable Markers?\b", "Marcadores de Alambres y Cables"),
    (r"\bWire Marking Sleeves?\b", "Mangas Marcadoras de Cable"),
    (r"\bHeat-Shrink(?:able)? Sleeves?\b", "Mangas Termocontraíbles"),
    (r"\bPermaSleeve(?:®|™)?\b", "PermaSleeve"),
    (r"\bRaised Panel(?: Labels?)?\b", "Etiquetas Tipo Placa en Relieve"),
    (r"\bTerminal Block(?: Labels?| Markers?)?\b", "Etiquetas para Borneras"),
    (r"\bCircuit Board(?: Labels?)?\b", "Etiquetas para Tarjetas Electrónicas PCB"),
    (r"\bRating Plate(?: Labels?)?\b", "Etiquetas de Placa de Características"),
    (r"\bPortable Label Printer\b", "Impresora Portátil de Etiquetas"),
    (r"\bLabel Printer\b", "Impresora de Etiquetas"),
    (r"\bBenchtop Printer\b", "Impresora de Escritorio"),
    (r"\bSleeve Printer\b", "Impresora de Mangas Termocontraíbles"),
    (r"\bIndustrial Printer\b", "Impresora Industrial"),
    (r"\bLabel Cartridge\b", "Cartucho de Etiquetas"),
    (r"\bPre-Printed\b", "Preimpreso"),
    (r"\bHigh Temperature\b", "Alta Temperatura"),
    (r"\bIndoor/Outdoor\b", "Interiores/Exteriores"),
    (r"\bAbrasion Resistant\b", "Resistente a la Abrasión"),
    (r"\bChemical Resistant\b", "Resistente a Químicos"),
    (r"\bRemovable\b", "Removible"),
    (r"\bPermanent\b", "Permanente"),
    (r"\bDouble-Sided\b", "Doble Cara"),
    (r"\bSingle-Sided\b", "Una Cara"),
    (r"\b1\" Core Materials?\b", "Materiales Núcleo de 1\""),
    (r"\b3\" Core Materials?\b", "Materiales Núcleo de 3\""),
    (r"\bSmall Core\b", "Núcleo Pequeño (1\")"),
    (r"\bOpen Core\b", "Núcleo Abierto (3\")"),
    (r"\bAccessories\b", "Accesorios"),
    (r"\bBattery Pack\b", "Batería Recargable"),
    (r"\bAC Adapter\b", "Adaptador de Corriente CA"),
    (r"\bHard Case\b", "Estuche Rígido"),
    (r"\bSoft Case\b", "Estuche Suave"),
    (r"\bCleaning Kit\b", "Kit de Limpieza"),
    (r"\bMedia Holder\b", "Porta-Rollos de Material"),
    (r"\bCutter\b", "Cortador"),
    (r"\bLabels?\b", "Etiquetas"),
    (r"\bTags?\b", "Tarjetas"),
    (r"\bRolls?\b", "Rollos"),
    (r"\bSleeves?\b", "Mangas"),
    (r"\bPaper\b", "Papel"),
    (r"\bCloth\b", "Tela"),
    (r"\bFlags?\b", "Banderas"),
    (r"\bContinuous\b", "Continuo"),
    (r"\bDie-Cut\b", "Precortado"),
    (r"\bBlack\b", "Negro"),
    (r"\bWhite\b", "Blanco"),
    (r"\bYellow\b", "Amarillo"),
    (r"\bClear\b", "Transparente"),
    (r"\bSilver\b", "Plateado"),
    (r"\bRed\b", "Rojo"),
    (r"\bBlue\b", "Azul"),
    (r"\bGreen\b", "Verde"),
    (r"\bOrange\b", "Naranja"),
    (r"\bGray\b", "Gris"),
    (r"\bGrey\b", "Gris"),
    (r"\bViolet\b", "Violeta"),
    (r"\bMatte\b", "Mate"),
    (r"\bGloss(?:y)?\b", "Brillante"),
    (r"\bPer Pkg\b", "por Paquete"),
    (r"\bPer Roll\b", "por Rollo"),
    (r"\bPer Row\b", "por Fila"),
    (r"\bPer Card\b", "por Tarjeta"),
    (r"\bCards?\b", "Tarjetas"),
    (r"\bPack(?:age)?\b", "Paquete"),
    (r"\bWire Gauge\b", "Calibre de Cable"),
    (r"\bPrinter\b", "Impresora"),
    (r"\bSoftware\b", "Software"),
    (r"\bCable\b", "Cable"),
    (r"\bWire\b", "Alambre"),
    (r"\bSupplies\b", "Consumibles"),
    (r"\bFoam Backed\b", "con Respaldo de Espuma"),
    (r"\bAggressive adhesive\b", "Adhesivo agresivo"),
    (r"\bsolvent resistance\b", "resistencia a solventes"),
    (r"\bMaterials?\b", "Materiales"),
    (r"\bSpecifications\b", "Especificaciones"),
    (r"\bOverview\b", "Descripción General"),
]

HEADER_KEY_ES = {
    "catalog #": "NoCatalogo",
    "catalog#": "NoCatalogo",
    "part number": "NoCatalogo",
    "no. de catálogo": "NoCatalogo",
    "no. de catalogo": "NoCatalogo",
    "no. de catálogo:": "NoCatalogo",
    "no. b": "NumeroMaterial",
    "b-number": "NumeroMaterial",
    "b-": "NumeroMaterial",
    "material": "Material",
    "color": "Color",
    "acabado": "Acabado",
    "finish": "Acabado",
    "description": "Descripcion",
    "descripción": "Descripcion",
    "descripcion": "Descripcion",
    "leyenda": "Leyenda",
    "legend": "Leyenda",
    "size": "Medida",
    "medida": "Medida",
    "medida pulg. (mm)": "Medida",
    "label width": "AnchoEtiqueta",
    "label width a": "AnchoEtiqueta",
    "ancho de etiq.": "AnchoEtiqueta",
    "ancho de etiqueta a": "AnchoEtiqueta",
    "ancho etiqueta a": "AnchoEtiqueta",
    "label height": "AltoEtiqueta",
    "label height b": "AltoEtiqueta",
    "altura de etiqueta": "AltoEtiqueta",
    "altura de etiqueta a": "AltoEtiqueta",
    "alto etiqueta b": "AltoEtiqueta",
    "long. d/ rollo": "LongitudRollo",
    "long. de rollo": "LongitudRollo",
    "longitud de rollo": "LongitudRollo",
    "longitud de etiqueta": "LongitudEtiqueta",
    "longitud": "Longitud",
    "print area": "AreaImpresion",
    "print area c": "AreaImpresion",
    "altura de impresión": "AlturaImpresion",
    "labels per roll": "EtiquetasPorRollo",
    "etiquetas por rollo": "EtiquetasPorRollo",
    "labels per row": "EtiquetasPorFila",
    "labels per pkg": "EtiquetasPorPaquete",
    "cantidad": "Cantidad",
    "cant.": "Cantidad",
    "qty": "Cantidad",
    "rec. ribbon": "RibbonRecomendado",
    "ribbon recomendado": "RibbonRecomendado",
    "ribbon rec.": "RibbonRecomendado",
    "cinta de impresión recomendada": "RibbonRecomendado",
    "wire gauge": "CalibreCable",
    "para alambre calibre": "CalibreCable",
    "tipo": "Tipo",
    "perforado": "Perforado",
    "factor de absorbencia (gl/gs)": "FactorAbsorbencia",
    "cap. de absorbencia (gal)": "CapacidadAbsorcionGal",
    "peso de envío (lbs)": "PesoEnvioLbs",
    "cant/ tarima": "CajasPorTarima",
    "cant/tarima": "CajasPorTarima",
    "sleeve width": "AnchoManga",
    "sleeve height": "AltoManga",
    "supplied diameter": "DiametroSuministrado",
    "recovered diameter": "DiametroRecuperado",
    "series description": "DescripcionSerie",
    "markers per card": "MarcadoresPorTarjeta",
    "cards per pkg": "TarjetasPorPaquete",
}


def clean_ws(text: str) -> str:
    if not text:
        return ""
    # Normalizar ligaduras comunes de PDFs en español
    text = (
        text.replace("\ufb01", "fi")
        .replace("\ufb02", "fl")
        .replace("\ufb00", "ff")
        .replace("\u2044", "/")
        .replace("\u00a0", " ")
        .replace("\u2013", "-")
        .replace("\u2014", "-")
    )
    text = re.sub(r"\s+", " ", text).strip()
    return text


def is_gibberish(text: str) -> bool:
    if not text:
        return False
    if GIBBERISH_CHARS_RE.search(text) or WEIRD_FONT_SEQ_RE.search(text):
        return True
    # Detectar cadenas con exceso de signos de fuente corrupta respecto al texto normal
    weird = sum(
        1
        for ch in text
        if ch in "¶†ØÆûê¢£ß¤§¬¦" or (ord(ch) > 255 and ch not in "®™°–—•“”‘’´×÷≥≤")
    )
    if weird >= 2:
        return True
    return False


def strip_prices(text: str) -> str:
    if not text:
        return ""
    # Eliminar menciones de costo/precio
    text = re.sub(r"\b(?:Costo|Precio|Price|USD|MXN|EUR)\s*[:=]?\s*[$€0-9.,*?-]*", "", text, flags=re.IGNORECASE)
    text = re.sub(r"[$€]\s*\d[\d.,]*", "", text)
    text = text.replace("$", "").replace("€", "")
    return clean_ws(text)


def translate_en_to_es(text: str) -> str:
    t = clean_ws(text)
    if not t:
        return ""
    low = t.lower()
    if low in EN_TO_ES_EXACT:
        return EN_TO_ES_EXACT[low]
    for pat, rep in EN_TO_ES_PHRASES:
        t = re.sub(pat, rep, t, flags=re.IGNORECASE)
    t = re.sub(r"\b(\d+(?:\.\d+)?)\s*'\s*x\s*", r"\1 pies x ", t)
    t = re.sub(r"\band\b", "y", t, flags=re.IGNORECASE)
    t = re.sub(r"\bfor\b", "para", t, flags=re.IGNORECASE)
    t = re.sub(r"\bwith\b", "con", t, flags=re.IGNORECASE)
    t = re.sub(r"\bon\b", "sobre", t, flags=re.IGNORECASE)
    return clean_ws(t)


def clean_sku(raw: str) -> str:
    if not raw:
        return ""
    s = clean_ws(raw)
    # Quitar asteriscos y marcadores de nota al pie al inicio/fin
    s = re.sub(r"^[\*\†\‡\•\-\s]+", "", s)
    s = re.sub(r"[\*\†\‡\s,.;:]+$", "", s)
    # Quitar espacios alrededor de guiones si PyMuPDF partió token
    s = re.sub(r"\s*-\s*", "-", s)
    return s.strip()


def is_valid_sku(code: str, allow_numeric: bool = False, strict_alnum: bool = False) -> bool:
    if not code or len(code) < 3 or len(code) > 32:
        return False
    if " " in code:
        return False
    if "*" in code or "?" in code or "$" in code or "€" in code:
        return False
    if is_gibberish(code):
        return False
    up = code.upper()
    if up in BAD_CODE_WORDS:
        return False
    # Numérico puro de 5-6 dígitos (evaluar ANTES de SIZE_ONLY_RE)
    if re.fullmatch(r"\d{5,6}", code):
        return allow_numeric
    if SIZE_ONLY_RE.match(code):
        return False
    if B_MATERIAL_ONLY_RE.match(code):
        return False
    # Evitar medidas con comillas o fracciones tipo 1-1/2", 3/4", 10x14, 15"x19"
    if '"' in code or "'" in code or "”" in code or "“" in code:
        return False
    if re.fullmatch(r"\d+(?:[/-]\d+)+", code):
        return False
    if re.fullmatch(r"\d{1,3}X\d{1,3}(?:X\d{1,3})?", up):
        return False
    if re.fullmatch(r"FIG\.?\d+[A-Z]?", up):
        return False
    if re.fullmatch(r"\d+(?:\.\d+)?(?:MM|CM|M|IN|FT|LBS?|GAL|V|W|A|DPI|MB|GB)", up):
        return False
    # Años sueltos
    if re.fullmatch(r"(?:19|20)\d{2}", code):
        return False
    if re.fullmatch(r"\d+", code):
        return False
    # Alfanumérico debe contener al menos una letra y al menos un dígito (salvo nombres de producto conocidos)
    has_digit = any(c.isdigit() for c in code)
    has_alpha = any(c.isalpha() for c in code)
    if not (has_digit and has_alpha):
        return False
    if strict_alnum:
        return bool(ALPHA_SKU_RE.match(up))
    return bool(re.match(r"^[A-Z0-9][A-Z0-9\-\./_]{2,31}$", up))


def extract_page_spans(page):
    """Extrae todos los spans limpios y no-gibberish de la página con bounding box."""
    spans = []
    d = page.get_text("dict")
    for b in d.get("blocks", []):
        if b.get("type") != 0:
            continue
        for l in b.get("lines", []):
            for s in l.get("spans", []):
                txt = clean_ws(s.get("text", ""))
                if not txt or is_gibberish(txt):
                    continue
                x0, y0, x1, y1 = s["bbox"]
                # Descartar texto muy pequeño superíndice ® / ™ aislado o pies de página extremos
                if y0 > 745 and re.fullmatch(r"\d{1,3}", txt):
                    continue
                spans.append({
                    "x0": float(x0),
                    "y0": float(y0),
                    "x1": float(x1),
                    "y1": float(y1),
                    "xc": (x0 + x1) / 2.0,
                    "yc": (y0 + y1) / 2.0,
                    "size": float(s.get("size", 8.0)),
                    "text": txt,
                })
    spans.sort(key=lambda s: (round(s["y0"], 1), round(s["x0"], 1)))
    return spans


def cluster_by_y(spans, tol=3.2):
    """Agrupa spans en bandas horizontales por cercanía en `y0`."""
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


def detect_page_title(spans, lang="es"):
    """Extrae título principal y subtítulos destacados de la página."""
    top_titles = [
        sp for sp in spans
        if sp["y0"] < 85 and sp["size"] >= 13.0
        and 35.0 <= sp["x0"] <= 565.0
        and "bradylatinamerica" not in sp["text"].lower()
        and not re.fullmatch(r"\d+", sp["text"])
    ]
    if not top_titles:
        top_titles = [
            sp for sp in spans
            if sp["y0"] < 125 and sp["size"] >= 11.5
            and 35.0 <= sp["x0"] <= 565.0
            and "bradylatinamerica" not in sp["text"].lower()
        ]
    rows = cluster_by_y(top_titles, tol=4.5)
    parts = []
    for _, r in rows[:2]:
        txt = clean_ws(" ".join(s["text"] for s in r))
        if txt and txt.lower() not in [p.lower() for p in parts]:
            parts.append(txt)
    title = strip_prices(" - ".join(parts))
    if lang == "en":
        title = translate_en_to_es(title)
    return title[:120]


def find_nearest_heading(spans, x_min, x_max, y_hdr, lang="es", default_title=""):
    """Busca el título de bloque o producto más cercano encima de una tabla dentro del mismo rango horizontal."""
    # Primero buscar encabezados destacados (>= 10.2pt) en todo el espacio por encima de y_hdr
    big_candidates = [
        sp for sp in spans
        if 35.0 <= sp["y0"] < (y_hdr - 5)
        and sp["xc"] >= (x_min - 12) and sp["xc"] <= (x_max + 12)
        and 35.0 <= sp["x0"] <= 565.0
        and sp["size"] >= 10.2
        and not sp["text"].startswith(("•", "ü", "-"))
        and "bradylatinamerica" not in sp["text"].lower()
        and "resumen del producto" not in sp["text"].lower()
        and "aplicaciones recomendadas" not in sp["text"].lower()
        and not re.match(r"^(?:figura|figure|fig\.)\s*\d+", sp["text"], re.IGNORECASE)
    ]
    if big_candidates:
        rows = cluster_by_y(big_candidates, tol=4.0)
        chosen = [rows[-1]]
        if len(rows) >= 2 and (rows[-1][0] - rows[-2][0]) <= 18.0:
            if abs(rows[-1][1][0]["size"] - rows[-2][1][0]["size"]) <= 1.2:
                chosen.insert(0, rows[-2])
        text = clean_ws(" ".join(" ".join(s["text"] for s in row[1]) for row in chosen))
        text = strip_prices(text)
        if lang == "en":
            text = translate_en_to_es(text)
        if len(text) >= 4 and text[0].isupper():
            return text[:130]

    candidates = [
        sp for sp in spans
        if (y_hdr - 165) <= sp["y0"] < (y_hdr - 5)
        and sp["x1"] >= (x_min - 25) and sp["x0"] <= (x_max + 25)
        and 35.0 <= sp["x0"] <= 565.0
        and sp["size"] >= 7.8
        and not sp["text"].startswith(("•", "ü", "-"))
        and ":" not in sp["text"]
        and "bradylatinamerica" not in sp["text"].lower()
        and "resumen del producto" not in sp["text"].lower()
        and "aplicaciones recomendadas" not in sp["text"].lower()
        and not re.match(r"^(?:figura|figure|fig\.)\s*\d+", sp["text"], re.IGNORECASE)
    ]
    if not candidates:
        return default_title

    rows = cluster_by_y(candidates, tol=4.0)
    rows_below_top = [r for r in rows if r[0] > 35 and r[1][0]["text"][:1].isupper()] or rows
    if not rows_below_top:
        return default_title
    chosen = [rows_below_top[-1]]
    if len(rows_below_top) >= 2 and (rows_below_top[-1][0] - rows_below_top[-2][0]) <= 17.5:
        if abs(rows_below_top[-1][1][0]["size"] - rows_below_top[-2][1][0]["size"]) <= 1.2:
            chosen.insert(0, rows_below_top[-2])
    text = " ".join(" ".join(s["text"] for s in row[1]) for row in chosen)
    text = strip_prices(text)
    if lang == "en":
        text = translate_en_to_es(text)
    return text[:130] if len(text) >= 4 else default_title


def extract_context_bullets(spans, x_min, x_max, y_hdr, lang="es"):
    """Extrae viñetas técnicas descriptivas encima de la tabla (máx. 350 chars)."""
    bullets = [
        sp for sp in spans
        if (y_hdr - 210) <= sp["y0"] < (y_hdr - 5)
        and sp["x1"] >= (x_min - 20) and sp["x0"] <= (x_max + 20)
        and 6.8 <= sp["size"] <= 10.5
        and "bradylatinamerica" not in sp["text"].lower()
        and not PRICE_RE.search(sp["text"])
        and "?" not in sp["text"]
    ]
    rows = cluster_by_y(bullets, tol=3.5)
    lines = []
    for _, r in rows:
        t = " ".join(s["text"] for s in r)
        if any(k in t.lower() for k in ("resumen del producto", "costo:", "aplicaciones recomendadas", "no. de catálogo", "catalog #", "part number")):
            continue
        if re.match(r"^(?:figura|figure|fig\.)\s*\d+", t, re.IGNORECASE):
            continue
        t = t.lstrip("•ü-* ").strip()
        if len(t) > 10:
            lines.append(t)
    joined = strip_prices(". ".join(lines[:5]))
    if lang == "en":
        joined = translate_en_to_es(joined)
    return joined[:380]


def parse_standard_tables(spans, cfg, page_title, records_out):
    """
    Detector multipropósito de tablas horizontales (simples, 2-up o 3-up en la página).
    Identifica cada encabezado `No. de catálogo` / `Catalog #` / `Part Number`, arma sus
    columnas por banda horizontal y lee fila a fila hasta el siguiente corte.
    """
    lang = cfg["lang"]
    hdr_anchors = []
    for sp in spans:
        low = sp["text"].lower()
        # Ignorar texto narrativo largo que solo menciona catálogo
        if len(sp["text"]) > 38:
            continue
        if (
            low.startswith("no. de catálogo")
            or low.startswith("no. de catalogo")
            or low.startswith("no. de cat.")
            or low.startswith("catálogo:")
            or low.startswith("catalogo:")
            or low in ("no. de", "catálogo", "catalogo", "cat.", "catalog #", "catalog#", "part number", "nº catálogo", "no. catálogo")
        ):
            # Si es "No. de", verificar que debajo haya "catálogo" o "cat."
            if low == "no. de":
                below_real = [
                    s2 for s2 in spans
                    if 4.0 <= (s2["y0"] - sp["y0"]) <= 12.0
                    and abs(s2["x0"] - sp["x0"]) <= 18.0
                    and ("catálogo" in s2["text"].lower() or "catalogo" in s2["text"].lower() or s2["text"].lower().startswith("cat."))
                ]
                if not below_real:
                    continue
                hdr_anchors.append((sp["x0"], sp["y0"], below_real[0]["y1"]))
            elif low in ("catálogo", "catalogo", "catálogo:", "catalogo:", "cat."):
                above = [
                    s2 for s2 in spans
                    if 4.0 <= (sp["y0"] - s2["y0"]) <= 12.0
                    and abs(sp["x0"] - s2["x0"]) <= 18.0
                    and "no. de" in s2["text"].lower()
                ]
                if above:
                    # Ya lo cubrimos desde "No. de"
                    continue
                if low != "cat.":
                    hdr_anchors.append((sp["x0"], sp["y0"], sp["y1"]))
            else:
                hdr_anchors.append((sp["x0"], sp["y0"], sp["y1"]))

    if not hdr_anchors:
        return 0

    # Ordenar encabezados por (y, x) y eliminar duplicados muy cercanos
    hdr_anchors.sort(key=lambda a: (round(a[1], 1), round(a[0], 1)))
    dedup_anchors = []
    for x0, y0, y1 in hdr_anchors:
        if any(abs(ax - x0) < 25 and abs(ay0 - y0) < 15 for ax, ay0, _ in dedup_anchors):
            continue
        dedup_anchors.append((x0, y0, y1))

    extracted = 0
    for idx, (ax, ay0, ay1) in enumerate(dedup_anchors):
        # Determinar límites horizontales [table_x0, table_x1]
        # Buscar anclas vecinas en la misma banda horizontal (ay0 ± 20pt)
        same_band_left = [ox for ox, oy0, _ in dedup_anchors if abs(oy0 - ay0) <= 22 and ox < ax - 20]
        same_band_right = [ox for ox, oy0, _ in dedup_anchors if abs(oy0 - ay0) <= 22 and ox > ax + 20]

        table_x0 = 15.0 if not same_band_left else max(same_band_left) + 120.0
        # Si hay una columna de Diagrama justo a la izquierda (ax ~ 70..150) sin tabla izquierda, ajustar x0
        if same_band_left:
            # Buscar el punto de corte limpio viendo dónde acaban los spans a la izquierda de ax
            table_x0 = max(ax - 120.0, max(same_band_left) + 130.0)
            # Mejor: buscar la menor x0 de encabezado pequeño cerca de ax en la misma banda
            hdr_left_candidates = [
                sp["x0"] for sp in spans
                if (ay0 - 12) <= sp["y0"] <= (ay1 + 6)
                and (ax - 115) <= sp["x0"] < ax
                and sp["size"] <= 7.8
                and any(w in sp["text"].lower() for w in ("diagram", "cortador", "series", "fig"))
            ]
            if hdr_left_candidates:
                table_x0 = min(hdr_left_candidates) - 5.0
            else:
                table_x0 = ax - 8.0
        else:
            table_x0 = 20.0

        table_x1 = 585.0
        if same_band_right:
            next_rx = min(same_band_right)
            # Si a la izquierda del siguiente anchor hay "Diagram" / "Para cortador" / "Series", cortar antes
            next_left_cands = [
                sp["x0"] for sp in spans
                if (ay0 - 12) <= sp["y0"] <= (ay1 + 6)
                and (next_rx - 115) <= sp["x0"] < next_rx
                and sp["size"] <= 7.8
                and any(w in sp["text"].lower() for w in ("diagram", "cortador", "series"))
            ]
            table_x1 = (min(next_left_cands) - 5.0) if next_left_cands else (next_rx - 8.0)

        # Determinar límite vertical inferior table_y1
        y_hdr_top = ay0 - 10.0
        y_hdr_bot = ay1 + 0.8
        lower_anchors = [
            oy0 for ox, oy0, _ in dedup_anchors
            if oy0 > ay1 + 8.0 and (table_x0 - 10) <= ox <= (table_x1 + 10)
        ]
        # También cortar si aparece un título grande (>= 10.5pt) dentro de la banda horizontal
        big_stops = [
            sp["y0"] for sp in spans
            if sp["y0"] > y_hdr_bot + 12.0
            and sp["size"] >= 10.8
            and sp["x0"] >= table_x0 - 15 and sp["x0"] <= table_x1
            and not PRICE_RE.search(sp["text"])
        ]
        stop_candidates = [748.0] + lower_anchors + big_stops
        table_y1 = min(stop_candidates)

        # Recolectar spans dentro de la banda de encabezado [y_hdr_top, y_hdr_bot] y [table_x0, table_x1]
        hdr_spans = [
            sp for sp in spans
            if y_hdr_top <= sp["y0"] <= y_hdr_bot
            and table_x0 <= sp["xc"] <= table_x1
            and sp["size"] <= 8.2
        ]
        # Caso especial BBP85 p. 6: el span dice "catálogo: Color" unido -> dividirlo virtualmente
        expanded_hdr = []
        for sp in hdr_spans:
            if "catálogo:" in sp["text"].lower() and "color" in sp["text"].lower():
                mid = sp["x0"] + (sp["x1"] - sp["x0"]) * 0.58
                expanded_hdr.append({**sp, "x1": mid - 2, "xc": (sp["x0"] + mid) / 2, "text": "No. de catálogo"})
                expanded_hdr.append({**sp, "x0": mid, "xc": (mid + sp["x1"]) / 2, "text": "Color"})
            else:
                expanded_hdr.append(sp)

        # Agrupar spans de encabezado en columnas por cercanía en x0
        expanded_hdr.sort(key=lambda s: (s["x0"], s["y0"]))
        cols = []
        for sp in expanded_hdr:
            # Intentar unir a columna existente si se solapa horizontalmente o |x0 - col_x0| <= 12
            placed = False
            for col in cols:
                if abs(sp["x0"] - col["x0"]) <= 13.0 or (sp["x0"] <= col["x1"] + 3.0 and sp["x1"] >= col["x0"] - 3.0 and abs(sp["y0"] - col["last_y"]) <= 10.5 and sp["y0"] > col["last_y"] - 2):
                    # Solo combinar si está en otra línea del encabezado (apilado verticalmente)
                    if abs(sp["y0"] - col["last_y"]) >= 3.0 or sp["text"].lower() in ("pulg.", "(mm)", "mm", "pies", "(m)", "a", "b", "c", "catálogo", "catalogo"):
                        col["texts"].append(sp["text"])
                        col["x0"] = min(col["x0"], sp["x0"])
                        col["x1"] = max(col["x1"], sp["x1"])
                        col["last_y"] = sp["y0"]
                        placed = True
                        break
            if not placed:
                cols.append({"x0": sp["x0"], "x1": sp["x1"], "last_y": sp["y0"], "texts": [sp["text"]]})

        cols.sort(key=lambda c: c["x0"])
        if not cols:
            continue

        # Localizar columna código
        code_col_idx = None
        for i, col in enumerate(cols):
            cname = clean_ws(" ".join(col["texts"])).lower()
            if any(k in cname for k in ("catálogo", "catalogo", "no. de cat", "catalog #", "catalog#", "part number")):
                code_col_idx = i
                break
        if code_col_idx is None:
            continue

        # Calcular fronteras [bx0, bx1] de cada columna por punto medio entre columnas
        col_bounds = []
        for i, col in enumerate(cols):
            bx0 = table_x0 if i == 0 else (cols[i - 1]["x1"] + col["x0"]) / 2.0
            # Si la columna anterior es muy estrecha y los datos de col[i] están alineados a col["x0"]
            if i > 0:
                bx0 = min(col["x0"] - 4.0, (cols[i - 1]["x1"] + col["x0"]) / 2.0)
                bx0 = max(bx0, cols[i - 1]["x0"] + 6.0)
            bx1 = table_x1 if i == len(cols) - 1 else cols[i + 1]["x0"] - 4.0
            raw_title = clean_ws(" ".join(col["texts"]))
            norm_key = normalize_col_key(raw_title, lang)
            col_bounds.append((bx0, bx1, norm_key, raw_title))

        # Leer filas de datos debajo del encabezado
        body_spans = [
            sp for sp in spans
            if y_hdr_bot <= sp["y0"] < table_y1
            and table_x0 <= sp["xc"] <= table_x1
            and sp["size"] <= 8.2
            and not sp["text"].startswith("*La impresora incluye")
            and "consúltelo" not in sp["text"].lower()
            and "continúa en la siguiente" not in sp["text"].lower()
        ]
        if not body_spans:
            continue

        section_heading = find_nearest_heading(spans, table_x0, table_x1, y_hdr_top, lang, page_title)
        context_desc = extract_context_bullets(spans, table_x0, table_x1, y_hdr_top, lang)

        # Agrupar body_spans en filas por y0
        body_rows = cluster_by_y(body_spans, tol=3.0)
        current_subhdr = ""

        for row_y, r_spans in body_rows:
            row_full = clean_ws(" ".join(s["text"] for s in r_spans))
            if not row_full or row_full.startswith("*") or "ver pág" in row_full.lower():
                continue
            # Ignorar líneas tipo notas al pie pequeñas o encabezados repetidos
            if any(k in row_full.lower() for k in ("no. de catálogo", "catalog #", "part number")):
                continue

            # Mapear spans de la fila a columnas
            cells = [""] * len(col_bounds)
            for sp in r_spans:
                assigned = False
                for ci, (bx0, bx1, _, _) in enumerate(col_bounds):
                    if bx0 <= sp["x0"] <= bx1:
                        cells[ci] = clean_ws(cells[ci] + " " + sp["text"])
                        assigned = True
                        break
                if not assigned:
                    # Buscar columna más cercana por x0
                    best_ci = min(range(len(col_bounds)), key=lambda ci: abs(sp["x0"] - cols[ci]["x0"]))
                    cells[best_ci] = clean_ws(cells[best_ci] + " " + sp["text"])

            raw_code_cell = cells[code_col_idx]
            candidate_code = clean_sku(raw_code_cell)

            # Detectar si la fila entera es un subencabezado de tabla (sin código válido en col código)
            if not is_valid_sku(candidate_code, allow_numeric=True, strict_alnum=False):
                # Si tiene texto en la columna izquierda y casi vacío el resto, es subencabezado
                non_empty = [c for c in cells if c]
                if len(non_empty) == 1 and len(non_empty[0]) >= 6 and not non_empty[0].isdigit():
                    sub = translate_en_to_es(non_empty[0]) if lang == "en" else non_empty[0]
                    if sub.lower() not in ("inch (mm)", "pulg. (mm)", "pulgadas (mm)") and not is_gibberish(sub) and not PRICE_RE.search(sub):
                        current_subhdr = sub[:110]
                elif len(r_spans) == 1 and len(row_full) >= 8 and not is_valid_sku(clean_sku(row_full), allow_numeric=True):
                    sub = translate_en_to_es(row_full) if lang == "en" else row_full
                    if sub.lower() not in ("inch (mm)", "pulg. (mm)", "pulgadas (mm)") and not PRICE_RE.search(sub):
                        current_subhdr = sub[:110]
                continue

            # Si candidate_code tiene tokens múltiples, tomar el primero si el segundo no parece código
            # Construcción del producto
            specs = {}
            desc_col_val = ""
            color_val = ""
            material_val = ""
            b_num_val = ""
            size_vals = []

            for ci, val in enumerate(cells):
                if ci == code_col_idx or not val:
                    continue
                val_clean = strip_prices(val)
                if not val_clean or val_clean == "-":
                    continue
                norm_k, raw_t = col_bounds[ci][2], col_bounds[ci][3]
                if lang == "en" and norm_k not in ("RibbonRecomendado", "NumeroMaterial", "Diagrama", "Figura"):
                    val_clean = translate_en_to_es(val_clean)

                if norm_k == "Descripcion":
                    desc_col_val = val_clean
                elif norm_k == "Color":
                    color_val = val_clean
                elif norm_k == "Material":
                    material_val = val_clean
                elif norm_k == "NumeroMaterial":
                    b_num_val = val_clean
                elif norm_k in ("AnchoEtiqueta", "AltoEtiqueta", "Medida", "LongitudRollo", "LongitudEtiqueta"):
                    size_vals.append(val_clean)

                if norm_k not in ("Diagrama", "Figura", "ParaCortadorXY") and len(norm_k) >= 2:
                    specs[norm_k] = val_clean

            title_ctx = current_subhdr or section_heading or page_title
            if current_subhdr and section_heading and current_subhdr.lower() not in section_heading.lower():
                if len(current_subhdr) < 45:
                    title_ctx = f"{section_heading} ({current_subhdr})"

            rec = build_product_record(
                code=candidate_code,
                title_ctx=title_ctx,
                page_title=page_title,
                context_desc=context_desc,
                desc_col_val=desc_col_val,
                color_val=color_val,
                material_val=material_val,
                b_num_val=b_num_val,
                size_vals=size_vals,
                specs=specs,
                cfg=cfg,
                page_num=cfg.get("_cur_page", 0),
            )
            records_out.append(rec)
            extracted += 1

    return extracted


def normalize_col_key(raw_title: str, lang: str) -> str:
    low = clean_ws(raw_title).lower().rstrip(":")
    for k, mapped in HEADER_KEY_ES.items():
        if low == k or low.startswith(k):
            return mapped
    if "no. de" in low or "catalog" in low:
        return "NoCatalogo"
    if "diagram" in low or "fig" in low:
        return "Diagrama"
    if "cortador" in low:
        return "ParaCortadorXY"
    if "calibre" in low or "gauge" in low:
        return "CalibreCable"
    if "ribbon" in low or "cinta" in low:
        return "RibbonRecomendado"
    if "color" in low:
        return "Color"
    if "material" in low:
        return "Material"
    if "leyenda" in low or "legend" in low:
        return "Leyenda"
    if "descrip" in low:
        return "Descripcion"
    if "ancho" in low or "width" in low:
        return "AnchoEtiqueta"
    if "alt" in low or "height" in low:
        return "AltoEtiqueta"
    if "long" in low or "length" in low:
        return "Longitud"
    if "rollo" in low or "roll" in low:
        return "EtiquetasPorRollo"
    if "cant" in low or "pkg" in low or "qty" in low:
        return "Cantidad"
    # PascalCase limpio en español
    cleaned = translate_en_to_es(raw_title) if lang == "en" else raw_title
    cleaned = re.sub(r"[^A-Za-z0-9ÁÉÍÓÚáéíóúÑñ]+", " ", cleaned).strip()
    parts = [p.capitalize() for p in cleaned.split()[:4] if p]
    return "".join(parts) or "Especificacion"


def parse_padlocks_pdf(spans, cfg, page_title, records_out):
    """
    Parser especializado para `Folleto de candados de seguridad Brady.pdf` (pp. 1-4):
    Tablas matriz laterales con bloques por material (Aluminio, Compacto, Acero retención llave, Acero)
    y subbloques por Arco (`Arco de 1"`, `Arco de 1-1/2"`, `Arco de 3/4"`, `Arco de 2"`, `Arco de 3"`).
    """
    extracted = 0
    # Dividir en columna izquierda (x < 295) y columna derecha (x >= 295)
    for zone_idx, (zx0, zx1) in enumerate([(15.0, 298.0), (298.0, 585.0)]):
        z_spans = [sp for sp in spans if zx0 <= sp["xc"] < zx1]
        if not z_spans:
            continue
        # Buscar título principal del bloque (sz >= 10.5)
        main_titles = [sp for sp in z_spans if sp["y0"] < 90 and sp["size"] >= 10.0]
        lock_type = clean_ws(" ".join(sp["text"] for sp in sorted(main_titles, key=lambda s: (s["y0"], s["x0"]))))
        if not lock_type:
            lock_type = "Candado de seguridad LOTO"
        bullets = extract_context_bullets(z_spans, zx0, zx1, 185.0, "es")

        rows = cluster_by_y(z_spans, tol=2.8)
        cur_arc = ""
        col_defs = []  # lista de (x0_min, label)

        for _, r in rows:
            line_txt = clean_ws(" ".join(s["text"] for s in r))
            if line_txt.lower().startswith("arco de"):
                cur_arc = line_txt
                continue
            # Detectar encabezado "Color | 1/Paquete | 6/Paquete | 3/Paquete..."
            if any(s["text"].lower() == "color" for s in r) and any("paquete" in s["text"].lower() for s in r):
                # Buscar línea superior de llaves ("Llaves diferentes" / "Llaves iguales") cerca de y
                y_col = r[0]["y0"]
                upper = [
                    sp for sp in z_spans
                    if 5.0 <= (y_col - sp["y0"]) <= 22.0
                    and ("llave" in sp["text"].lower() or "diferent" in sp["text"].lower() or "igual" in sp["text"].lower())
                ]
                col_defs = []
                for sp in r:
                    if sp["text"].lower() == "color":
                        continue
                    key_lbl = "Llaves diferentes"
                    # Buscar etiqueta arriba cercana en x
                    near_up = [u for u in upper if abs(u["xc"] - sp["xc"]) <= 38]
                    near_up_txt = " ".join(u["text"] for u in sorted(near_up, key=lambda u: u["y0"])).lower()
                    if "igual" in near_up_txt:
                        key_lbl = "Llaves iguales"
                    col_defs.append((sp["x0"] - 10.0, f"{key_lbl} - {sp['text']}"))
                continue

            # Fila de datos: primer span es Color, siguientes son códigos de 5-6 dígitos
            if not col_defs:
                continue
            codes_in_row = [s for s in r if re.fullmatch(r"\d{5,6}", clean_sku(s["text"]))]
            if not codes_in_row:
                continue
            color_spans = [s for s in r if not re.fullmatch(r"\d{5,6}", clean_sku(s["text"])) and s["x0"] < (col_defs[0][0] + 5)]
            color_name = clean_ws(" ".join(s["text"] for s in color_spans)) or "Estándar"
            if len(color_name) > 25 or ":" in color_name:
                continue

            for cs in codes_in_row:
                code = clean_sku(cs["text"])
                # Emparejar con la columna más cercana por x0
                best_col = min(col_defs, key=lambda cd: abs(cs["x0"] - (cd[0] + 10.0)))
                key_pkg_info = best_col[1]
                key_type, pkg_qty = (key_pkg_info.split(" - ", 1) + [""])[:2]
                specs = {
                    "Color": color_name,
                    "MedidaArco": cur_arc or "Estándar",
                    "SistemaLlave": key_type,
                    "Empaque": pkg_qty,
                    "AplicacionLOTO": "Bloqueo y Etiquetado de Seguridad Industrial (LOTO)",
                }
                rec = build_product_record(
                    code=code,
                    title_ctx=f"{lock_type} ({cur_arc})" if cur_arc else lock_type,
                    page_title=lock_type,
                    context_desc=bullets,
                    desc_col_val=f"{lock_type}, color {color_name}, {cur_arc}, {key_type} ({pkg_qty})".strip(", "),
                    color_val=color_name,
                    material_val=lock_type,
                    b_num_val="",
                    size_vals=[cur_arc] if cur_arc else [],
                    specs=specs,
                    cfg=cfg,
                    page_num=cfg.get("_cur_page", 0),
                    force_bl="Seguridad Industrial y Máquinas",
                    force_family="Bloqueo y Etiquetado (LOTO)",
                    force_series="Candados de Seguridad LOTO Brady",
                )
                records_out.append(rec)
                extracted += 1
    return extracted


def parse_mro_special_matrices(spans, cfg, page_title, records_out):
    """
    Captura tablas matriciales especiales en `Identifcación de seguridad_ instalaciones y equipo.pdf`:
    1) Rejillas de Señalamientos (pp. 26-51): triples `[SKU 5-6 dígitos] [Medida X" x Y"] [Material B-xxx]`
    2) Matrices de Letras/Números por color (p. 62) o medidas por fila/columna (p. 73, p. 152)
    """
    extracted = 0
    seen_here = set()
    pnum = cfg.get("_cur_page", 0)

    # 1. Rejillas de Señalamientos (páginas 26 a 52)
    if 26 <= pnum <= 52 or "señalamiento" in page_title.lower() or "riesgo" in page_title.lower():
        rows = cluster_by_y(spans, tol=2.2)
        for _, r in rows:
            # Buscar spans numéricos de 5-6 dígitos seguidos por una dimensión (ej. 10" x 7") y B-xxx dentro de x + 90
            for idx, sp in enumerate(r):
                code = clean_sku(sp["text"])
                if not re.fullmatch(r"\d{5,6}", code):
                    continue
                # Buscar compañeros a la derecha dentro de 95pt en la misma línea
                mates = [m for m in r if sp["x1"] < m["x0"] <= sp["x0"] + 98.0]
                if not mates:
                    continue
                mate_txt = " ".join(m["text"] for m in mates)
                # Confirmar que tiene medida o material B-xxx para evitar falsos positivos
                has_dim = bool(re.search(r'\d+"\s*x\s*\d+"|\d+(?:\.\d+)?\s*(?:cm|mm|pulg)', mate_txt, re.IGNORECASE))
                bmat_m = re.search(r"\b(B-\d{3,4})\b", mate_txt, re.IGNORECASE)
                if not (has_dim or bmat_m):
                    continue
                dim_val = ""
                for m in mates:
                    if '"' in m["text"] or "x" in m["text"].lower():
                        dim_val = m["text"]
                        break
                b_num = bmat_m.group(1).upper() if bmat_m else ""
                if code in seen_here:
                    continue
                seen_here.add(code)
                specs = {}
                if dim_val:
                    specs["Medida"] = dim_val
                if b_num:
                    specs["NumeroMaterial"] = b_num
                rec = build_product_record(
                    code=code,
                    title_ctx=page_title or "Señalamiento de Seguridad Industrial",
                    page_title=page_title,
                    context_desc=f"{page_title}. Señalamiento industrial Brady resistente para planta e instalaciones.",
                    desc_col_val=f"{page_title} {dim_val} {b_num}".strip(),
                    color_val="",
                    material_val=b_num,
                    b_num_val=b_num,
                    size_vals=[dim_val] if dim_val else [],
                    specs=specs,
                    cfg=cfg,
                    page_num=pnum,
                    force_family="Señalamientos de Seguridad Industrial",
                    force_series="Señalamientos de Seguridad y Normatividad Brady",
                )
                records_out.append(rec)
                extracted += 1

    # 2. Matrices horizontales con encabezados de Colores o Medidas de rollo (ej. p. 62, p. 152)
    rows = cluster_by_y(spans, tol=2.8)
    matrix_cols = []  # [(x0, x1, col_label)]
    matrix_title = page_title
    for r_y, r in rows:
        # Detectar fila encabezado con >= 3 colores o medidas de rollo (ej. 4.000"x100')
        color_hits = [s for s in r if s["text"].lower() in ("negro", "blanco", "rojo", "verde", "azul", "amarillo", "naranja", "gris")]
        roll_hits = [s for s in r if re.search(r'\d+(?:\.\d+)?["”]?\s*x\s*\d+', s["text"], re.IGNORECASE)]
        if len(color_hits) >= 4:
            # Si hay dos bloques repetidos (ej. p. 62 izquierdo y derecho), dividir por bloques
            matrix_cols = []
            # Revisar si hay otro conjunto con Negro...Amarillo
            for s in r:
                if s["text"].lower() in ("negro", "blanco", "rojo", "verde", "azul", "amarillo", "naranja", "gris"):
                    matrix_cols.append((s["x0"] - 4, s["x1"] + 15, ("Color", s["text"])))
            continue
        if len(roll_hits) >= 3:
            matrix_cols = [(s["x0"] - 4, s["x1"] + 25, ("Medida", s["text"])) for s in roll_hits]
            continue

        if matrix_cols:
            codes_in_row = [s for s in r if re.fullmatch(r"\d{5,6}", clean_sku(s["text"]))]
            if len(codes_in_row) >= 2:
                # Buscar etiqueta de fila a la izquierda
                first_col_x = matrix_cols[0][0]
                left_lbls = [s["text"] for s in r if s["x0"] < first_col_x - 2 and len(s["text"]) <= 28]
                row_label = clean_ws(" ".join(left_lbls))
                for cs in codes_in_row:
                    code = clean_sku(cs["text"])
                    if code in seen_here:
                        continue
                    best_c = min(matrix_cols, key=lambda mc: abs(cs["x0"] - mc[0]))
                    if abs(cs["x0"] - best_c[0]) > 45:
                        continue
                    seen_here.add(code)
                    kind, val = best_c[2]
                    specs = {kind: val}
                    if row_label:
                        specs["Variante"] = row_label
                    rec = build_product_record(
                        code=code,
                        title_ctx=matrix_title,
                        page_title=page_title,
                        context_desc="",
                        desc_col_val=f"{matrix_title} {row_label} {val}".strip(),
                        color_val=val if kind == "Color" else row_label,
                        material_val="",
                        b_num_val="",
                        size_vals=[val] if kind == "Medida" else [],
                        specs=specs,
                        cfg=cfg,
                        page_num=pnum,
                    )
                    records_out.append(rec)
                    extracted += 1
            elif any(s["size"] >= 10.5 for s in r):
                matrix_cols = []

    return extracted


def infer_taxonomy(code: str, title_ctx: str, page_title: str, cfg: dict, force_bl=None, force_family=None, force_series=None):
    """Clasifica BusinessLine, Family y Series en español de forma limpia y consistente."""
    bl = force_bl or cfg["default_bl"]
    text = f"{code} {title_ctx} {page_title}".lower()

    if bl == "Control de Derrames y Absorbentes Industriales (SPC)":
        if any(k in text for k in ("kit", "ska-", "sko-", "skh-", "skm-")):
            fam = "Kits de Respuesta a Derrames"
        elif any(k in text for k in ("tarima", "contención", "contencion", "derrames", "piso", "cubierta")):
            fam = "Tarimas y Contención Secundaria"
        elif any(k in text for k in ("barrera", "calceta", "almohadilla", "marino")):
            fam = "Barreras, Calcetas y Almohadillas Absorbentes"
        elif any(k in text for k in ("alfombra", "tapete", "estera", "trackmat", "battlemat", "sorb")):
            fam = "Tapetes y Alfombras Absorbentes"
        elif "aceite" in text or code.upper().startswith(("ENV", "SPC", "OIL", "SXT", "BPO")):
            fam = "Toallas y Rollos Solo Aceite (SPC)"
        elif "químic" in text or "quimic" in text:
            fam = "Toallas y Rollos para Químicos (SPC)"
        else:
            fam = "Toallas y Rollos Absorbentes Universales (SPC)"
        return bl, fam, "Brady SPC Absorbentes y Contención"

    if (
        force_bl == "Seguridad Industrial y Máquinas"
        or any(k in text for k in ("candado", "lockout", "loto", "bloqueo de", "estación de bloqueo", "aldaba", "sello de metal", "sellos de plástico", "sellos para bloqueo"))
    ):
        bl = "Seguridad Industrial y Máquinas"
        fam = force_family or "Bloqueo y Etiquetado (LOTO)"
        ser = force_series or "Seguridad y Bloqueo LOTO Brady"
        return bl, fam, ser

    # Marcado, Señalización e Identificación Industrial
    if any(k in text for k in ("impresora", "printer", "estuche", "adaptador", "batería", "funda", "lápiz", "limpieza de cabeza")) and any(k in text for k in ("m511", "s3700", "s3100", "bbp85", "bbp33", "bbp31", "bbp12", "bmp21", "bmp41", "bmp51", "bmp61", "bmp71", "i5100", "i7100", "i3300")):
        fam = "Impresoras de Etiquetas y Accesorios"
    elif any(k in text for k in ("ribbon", "cinta de impresión", "r43", "r49", "r60", "r61", "r62", "r64", "r66", "r67", "b30-r")):
        fam = "Ribbons de Transferencia Térmica"
    elif any(k in text for k in ("permasleeve", "termocontra", "pspt", "bm71-")):
        fam = "Mangas Termocontraíbles PermaSleeve"
    elif any(k in text for k in ("autolaminable", "self-lam", "-427", "tmxm", "wm-", "wml-", "marcadores de cables", "alambre")):
        fam = "Etiquetas y Marcadores para Cables y Alambres"
    elif any(k in text for k in ("señalamiento", "admisión", "alerta", "riesgo eléctrico", "espacio confinado", "emergencia", "incendio", "bradyglo", "arco")):
        fam = force_family or "Señalamientos de Seguridad Industrial"
    elif any(k in text for k in ("tubería", "tuberia", "flujo direccional", "válvula", "valvula")):
        fam = "Marcadores de Tubería y Válvulas"
    elif any(k in text for k in ("poliimida", "esd", "b-717", "b-718", "b-719", "pcb", "electrónic")):
        fam = "Etiquetas de Alta Temperatura y Electrónica PCB"
    elif any(k in text for k in ("tarjet", "insignia", "etiqueta", "poliéster", "vinilo", "tht-", "b30", "b33", "m4", "m5", "m21", "m61", "m71")):
        fam = "Etiquetas y Consumibles Industriales"
    elif any(k in text for k in ("software", "workstation", "link360", "markware", "bws-")):
        fam = "Software de Diseño y Seguridad"
    else:
        fam = force_family or "Identificación Industrial y Señalización"

    # Serie
    up = code.upper()
    if force_series:
        ser = force_series
    elif up.startswith(("M4-", "M4C-", "M5-", "M5C-", "M511", "M51-", "M211-")):
        ser = "Impresora M511 / Cartuchos M4-M5"
    elif up.startswith(("M21-", "BMP21")):
        ser = "Impresora Portátil BMP21-PLUS"
    elif up.startswith(("MC-", "MC1-", "M61-", "PTL", "BMP41", "BMP51", "BMP61")):
        ser = "Impresoras Portátiles BMP41 / BMP51 / BMP61"
    elif up.startswith(("M71-", "BM71-", "BM-", "BMP71")):
        ser = "Impresora Portátil BMP71"
    elif up.startswith(("B30-", "B30C-", "S3700", "S3100")):
        ser = "Impresora Multicolor S3700 / Serie B30"
    elif up.startswith(("B33-", "B33C-", "BBP33", "BBP31", "I3300")):
        ser = "Impresoras de Escritorio BBP33 / i3300"
    elif "bbp85" in text or up.startswith(("BBP85", "B85-")):
        ser = "Impresora Gran Formato BBP85"
    elif up.startswith(("THT", "R43", "R49", "R60", "R61", "R62", "R64", "R66", "R67", "R68", "R79")) or any(k in text for k in ("i5100", "i7100", "tht")):
        ser = "Transferencia Térmica Industrial THT / i5100 / i7100"
    elif "permasleeve" in text or up.startswith("PSPT"):
        ser = "PermaSleeve Termocontraíble"
    else:
        ser = "Identificación Industrial Brady"

    return bl, fam, ser


def build_product_record(
    code,
    title_ctx,
    page_title,
    context_desc,
    desc_col_val,
    color_val,
    material_val,
    b_num_val,
    size_vals,
    specs,
    cfg,
    page_num,
    force_bl=None,
    force_family=None,
    force_series=None,
):
    bl, fam, ser = infer_taxonomy(code, title_ctx, page_title, cfg, force_bl, force_family, force_series)

    # Construir Nombre conciso y rico en palabras clave técnicas
    base_name = strip_prices(desc_col_val or title_ctx or page_title or fam)
    base_name = clean_ws(base_name)
    extras = []
    if b_num_val and b_num_val.lower() not in base_name.lower():
        extras.append(b_num_val)
    if material_val and material_val.lower() not in base_name.lower() and len(material_val) < 35:
        extras.append(material_val)
    if color_val and color_val.lower() not in base_name.lower() and len(color_val) < 30:
        extras.append(color_val)
    if size_vals:
        dim_joined = " x ".join(size_vals[:2])
        if dim_joined.lower() not in base_name.lower() and len(dim_joined) < 35:
            extras.append(dim_joined)

    # Si base_name es muy genérico o igual a title_ctx, enriquecerlo
    if title_ctx and len(base_name) < 28 and title_ctx.lower() not in base_name.lower():
        full_name = f"{title_ctx} - {base_name}"
    else:
        full_name = base_name
    if extras:
        full_name = f"{full_name} ({', '.join(extras)})"
    if "brady" not in full_name.lower():
        full_name = f"{full_name} Brady"
    if len(full_name) > 175:
        full_name = full_name[:172].rsplit(" ", 1)[0] + "..."

    # Descripción técnica completa sin precios ni viñetas sueltas
    desc_parts = []
    if desc_col_val and desc_col_val.lower() not in title_ctx.lower():
        desc_parts.append(desc_col_val)
    if context_desc:
        desc_parts.append(context_desc)
    elif title_ctx:
        desc_parts.append(f"Solución industrial Brady de la línea {fam}: {title_ctx}.")
    description = strip_prices(". ".join(desc_parts)).replace("•", " ").replace("..", ".")
    description = clean_ws(description) or f"Producto oficial Brady serie {ser} para {fam.lower()}."
    if len(description) > 450:
        description = description[:447].rsplit(" ", 1)[0] + "..."

    # Aplicación práctica en español
    if bl == "Seguridad Industrial y Máquinas":
        application = "Bloqueo y etiquetado (LOTO), consignación de energías peligrosas, seguridad eléctrica y mantenimiento industrial."
    elif bl == "Control de Derrames y Absorbentes Industriales (SPC)":
        application = "Control, absorción y contención rápida de derrames industriales de aceites, solventes, refrigerantes, agua o químicos."
    elif "cable" in fam.lower() or "permasleeve" in fam.lower():
        application = "Identificación permanente de cables, alambres, tableros eléctricos, redes de datos y automatización industrial."
    elif "señalamiento" in fam.lower() or "tubería" in fam.lower():
        application = "Señalización normativa de seguridad industrial, prevención de riesgos (OSHA/ANSI/GHS) e identificación de tuberías."
    else:
        application = "Etiquetado industrial de alta durabilidad para tableros eléctricos, activos, almacenes, laboratorios y manufactura."

    clean_specs = {}
    for k, v in specs.items():
        if v and not PRICE_RE.search(str(v)) and "?" not in str(v):
            clean_specs[k] = strip_prices(str(v))
    clean_specs["CatalogoOrigen"] = f"{cfg['source_label']} (Pág. {page_num})"

    return {
        "Brand": "Brady",
        "BusinessLine": bl,
        "Family": fam,
        "Series": ser,
        "Code": code,
        "Name": strip_prices(full_name),
        "Description": description,
        "TechnicalSpecs": json.dumps(clean_specs, ensure_ascii=False),
        "Application": application,
        "_priority": 1 if cfg["lang"] == "es" else 2,
    }


def parse_wire_cards_en(spans, cfg, page_title, records_out):
    """Captura tarjetas preimpresas de cables en wire_en (pp. 219-225, ej. TMXM-0-PK, WM-*) sin columna 'Catalog #'."""
    extracted = 0
    rows = cluster_by_y(spans, tol=2.8)
    for _, r in rows:
        for sp in r:
            code = clean_sku(sp["text"])
            if not re.match(r"^(?:TMXM|WM|WML|BWS)-[A-Z0-9\-\./]+$", code, re.IGNORECASE):
                continue
            if not is_valid_sku(code, allow_numeric=False):
                continue
            # Buscar leyenda a la izquierda o specs en la fila
            left = [s["text"] for s in r if s["x1"] < sp["x0"] and len(s["text"]) <= 25]
            legend = left[0] if left else ""
            specs = {"Tipo": "Tarjeta Marcadora de Cables Preimpresa"}
            if legend:
                specs["Leyenda"] = legend
            rec = build_product_record(
                code=code,
                title_ctx=page_title or "Tarjetas Marcadoras de Cables Preimpresas",
                page_title=page_title,
                context_desc="Tarjetas marcadoras preimpresas Brady para identificación rápida de alambres y cables.",
                desc_col_val=f"Tarjeta marcadora de cables leyenda '{legend}'" if legend else "Tarjeta marcadora de cables",
                color_val="",
                material_val="Película de Vinilo / Tela de Vinilo",
                b_num_val="",
                size_vals=[],
                specs=specs,
                cfg=cfg,
                page_num=cfg.get("_cur_page", 0),
                force_family="Etiquetas y Marcadores para Cables y Alambres",
                force_series="Tarjetas Marcadoras de Cables Brady",
            )
            records_out.append(rec)
            extracted += 1
    return extracted


def load_existing_non_brady_codes():
    if not os.path.exists(LOCAL_DB_PATH):
        return {}
    conn = sqlite3.connect(LOCAL_DB_PATH)
    cur = conn.cursor()
    cur.execute("SELECT UPPER(Code), Brand FROM ProductsCatalog WHERE Brand != 'Brady'")
    mapping = {r[0]: r[1] for r in cur.fetchall()}
    conn.close()
    return mapping


def main():
    all_raw = []
    per_pdf_counts = []

    print("[FASE 1] Extrayendo los 7 PDFs de Catalogos/brady/ ...", flush=True)
    for cfg in PDF_CONFIGS:
        path = os.path.join(BRADY_DIR, cfg["filename"])
        if not os.path.exists(path):
            raise FileNotFoundError(f"No encontrado: {path}")
        doc = pymupdf.open(path)
        n_pages = len(doc)
        p_start = cfg["page_start"]
        p_end = min(n_pages, cfg["page_end"]) if cfg["page_end"] else n_pages

        pdf_records = []
        for pno in range(p_start, p_end):
            cfg["_cur_page"] = pno + 1
            page = doc[pno]
            spans = extract_page_spans(page)
            if not spans:
                continue
            page_title = detect_page_title(spans, cfg["lang"])

            if cfg["mode"] == "padlocks":
                parse_padlocks_pdf(spans, cfg, page_title, pdf_records)
            else:
                parse_standard_tables(spans, cfg, page_title, pdf_records)
                if cfg["mode"] == "mro_es":
                    parse_mro_special_matrices(spans, cfg, page_title, pdf_records)
                elif cfg["mode"] == "wire_en":
                    parse_wire_cards_en(spans, cfg, page_title, pdf_records)

        doc.close()
        per_pdf_counts.append((cfg["filename"], n_pages, len(pdf_records)))
        print(f"  - {cfg['filename']} ({n_pages} pp): {len(pdf_records)} registros crudos", flush=True)
        all_raw.extend(pdf_records)

    # Deduplicación inteligente: prioridad 1 (español) > 2 (inglés), y dentro de igual prioridad, ficha más rica
    dedup = {}
    dups_count = 0
    for rec in all_raw:
        cu = rec["Code"].strip().upper()
        if cu not in dedup:
            dedup[cu] = rec
        else:
            dups_count += 1
            prev = dedup[cu]
            if rec["_priority"] < prev["_priority"]:
                dedup[cu] = rec
            elif rec["_priority"] == prev["_priority"] and len(rec["TechnicalSpecs"]) > len(prev["TechnicalSpecs"]):
                dedup[cu] = rec

    # Verificar cero colisiones contra otras 12 marcas ya presentes en agente_ventas.db
    existing_other = load_existing_non_brady_codes()
    collisions_resolved = 0
    final_items = []
    final_code_set = set()

    for cu, rec in dedup.items():
        rec.pop("_priority", None)
        orig_code = rec["Code"]
        if cu in existing_other:
            # Resolver colisión numérica o de código sin perder el SKU Brady
            new_code = f"BRADY-{orig_code}"
            specs_d = json.loads(rec["TechnicalSpecs"])
            specs_d["CodigoOriginalBrady"] = orig_code
            rec["TechnicalSpecs"] = json.dumps(specs_d, ensure_ascii=False)
            rec["Code"] = new_code
            collisions_resolved += 1
        final_u = rec["Code"].upper()
        if final_u in final_code_set:
            continue
        final_code_set.add(final_u)
        final_items.append(rec)

    # Verificación estricta de cero precios y cero gibberish sobre texto legible
    price_hits = 0
    gibberish_hits = 0
    for it in final_items:
        specs_vals = " ".join(str(v) for v in json.loads(it["TechnicalSpecs"]).values())
        blob = f"{it['Family']} {it['Series']} {it['Name']} {it['Description']} {specs_vals} {it['Application']}"
        if PRICE_RE.search(blob):
            price_hits += 1
        if is_gibberish(blob):
            gibberish_hits += 1

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(final_items, f, ensure_ascii=False, indent=2)

    print("\n[RESUMEN EXTRACCIÓN BRADY]")
    for fn, npg, cnt in per_pdf_counts:
        print(f"  * {fn}: {cnt} crudos ({npg} pp)")
    print(f"  Total crudo combinado : {len(all_raw)}")
    print(f"  Duplicados fusionados : {dups_count}")
    print(f"  Colisiones resueltas  : {collisions_resolved}")
    print(f"  TOTAL ÚNICOS BRADY    : {len(final_items)}")
    print(f"  PriceHits             : {price_hits}")
    print(f"  GibberishHits         : {gibberish_hits}")

    bl_counts = Counter(x["BusinessLine"] for x in final_items)
    print("\n[DISTRIBUCIÓN POR LÍNEA DE NEGOCIO]")
    for bl, c in bl_counts.most_common():
        print(f"  - {bl}: {c}")

    ser_counts = Counter(x["Series"] for x in final_items)
    print("\n[TOP 15 SERIES BRADY]")
    for s, c in ser_counts.most_common(15):
        print(f"  - {s}: {c}")

    # Muestra representativa de distintas fuentes
    print("\n[MUESTRA DE 12 PRODUCTOS EXTRAÍDOS]")
    step = max(1, len(final_items) // 12)
    for sample in final_items[::step][:12]:
        print(f"  [{sample['Code']}] ({sample['BusinessLine']} / {sample['Series']}) -> {sample['Name'][:95]}")


if __name__ == "__main__":
    main()
