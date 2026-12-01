#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor integral en español para el catálogo oficial de GENERAL ELECTRIC
(`Catalogos/generalelectric/Brochure-MATERIALES-GAMA-MODULARES-GENERAL-ELECTRIC-GERER-L-ENERGIE-SAC.pdf`).

Características técnicas:
- Un solo proceso `pymupdf` leyendo `page.get_text("dict")` a nivel de `spans` y coordenadas
  (sin `page.find_tables()` ni `ProcessPoolExecutor`).
- Soporta las 4 variantes oficiales de columnas de pedido del catálogo GE Industrial Solutions:
  1) `Cat #` + `Código GE` (toma `Cat #` como `Code` principal y guarda `CodigoGE` en
     `TechnicalSpecs` y `Description` para indexación FTS5 dual).
  2) `Cat. No.` (arrancadores suaves ASTAT S / ASTAT XT, etc.).
  3) `Modelo` (variadores de velocidad Serie AF-6: AF-60 LP, AF-650 GP, AF-600 FP).
  4) `Código GE` / `Referencia` cuando es la única columna de código disponible.
- Propaga etiquetas de grupo combinadas verticalmente (polos, curva, filamento/LED, etc.).
- Descarta tablas puramente técnicas sin códigos de pedido y filtra estrictamente cualquier precio.
- Verifica colisiones contra códigos ya presentes de otras marcas en `agente_ventas.db`.
"""

import json
import os
import re
import sqlite3
from collections import Counter
import pymupdf

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
GE_PDF_PATH = os.path.join(
    BASE_DIR,
    "Catalogos",
    "generalelectric",
    "Brochure-MATERIALES-GAMA-MODULARES-GENERAL-ELECTRIC-GERER-L-ENERGIE-SAC.pdf",
)
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_ge_data.json")
LOCAL_DB_PATH = os.path.join(BASE_DIR, "agente_ventas.db")

PRICE_RE = re.compile(r"[$€]|\b(?:precio|tarifa|price|msrp|usd|mxn|eur)\b", re.IGNORECASE)

BAD_SKU_WORDS = {
    "CAT", "CAT.", "NO.", "MODELO", "CÓDIGO", "CODIGO", "GE", "EMPAQUE", "CORRIENTE",
    "POLOS", "TENSIÓN", "TENSION", "BOBINA", "CONTACTOS", "AUXILIARES", "FUSIBLE",
    "TAMAÑO", "TAMANO", "POTENCIA", "GRADO", "IP20", "IP21", "IP54", "IP55", "IP65",
    "IP66", "SERIE", "DESCRIPCIÓN", "DESCRIPCION", "REFERENCIA", "ALIMENTACIÓN",
    "ALIMENTACION", "SERVICIO", "LIGERO", "NORMAL", "SEVERO", "MIN", "MAX", "FIJO",
    "FIJA", "FILAMENTO", "MONO", "LED", "1NA", "1NC", "2NA", "2NC", "3NA", "4NA",
    "SPDT", "DPDT", "AC3", "AC1", "NONE", "N/A", "STD", "IEC", "NEMA", "DIN",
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


def strip_prices(text: str) -> str:
    if not text:
        return ""
    text = re.sub(r"[$€]\s*\d[\d.,]*", "", text)
    text = re.sub(r"\b(?:precio|tarifa|price|usd|mxn|eur)\s*[:=]?\s*[\d.,]*", "", text, flags=re.IGNORECASE)
    return clean_ws(text.replace("$", "").replace("€", ""))


def normalize_code(raw: str) -> str:
    s = clean_ws(raw)
    s = re.sub(r"[\*\†\‡,;:\.]+$", "", s)
    s = re.sub(r"\s+", "", s)
    return s


def is_valid_ge_code(code: str, allow_numeric: bool = False) -> bool:
    if not code or len(code) < 3 or len(code) > 22:
        return False
    if code.startswith(".") or code.endswith("."):
        return False
    if "$" in code or "€" in code:
        return False
    up = code.upper()
    if up in BAD_SKU_WORDS:
        return False
    if re.search(r"(?:VAC|VDC|KHZ|MHZ|KVA|MVA)$", up) or re.search(r"\d+(?:VAC|VDC)", up):
        return False
    if re.match(r"^\d+(?:[.,]\d+)?-\d+(?:[.,]\d+)?A[A-Z]", up):
        return False
    if re.match(r"^FIJ[OA][A-Z]{2,}", up):
        return False
    # Rechazar magnitudes/amperajes/tensiones/tamaños sueltos
    if re.fullmatch(r"\d+(?:[.,/xX-]\d+)*(?:A|KA|MA|V|VAC|VDC|KW|HP|HZ|MM|CM|P|POLOS|MS|MIN|SEG|HR)?", up):
        # Permitir únicamente códigos GE numéricos puros de 5-7 dígitos cuando vienen en columna Código GE
        if allow_numeric and re.fullmatch(r"\d{5,7}", code):
            return True
        return False
    if re.fullmatch(r"\d{5,7}", code):
        return allow_numeric
    if re.fullmatch(r"\d+", code):
        return False
    # Alfanumérico (puede llevar punto como GT251C0.5 o barra como SF1/8X31 o guiones)
    has_alpha = any(c.isalpha() for c in code)
    has_digit = any(c.isdigit() for c in code)
    if not (has_alpha and has_digit):
        return False
    return bool(re.match(r"^[A-Z0-9][A-Z0-9\-\./_]{2,21}$", up))


def extract_skus_from_cell(cell_text: str, allow_numeric: bool = False):
    if not cell_text:
        return [], [], []
    alpha_skus = []
    num_codes = []
    extras = []
    seen_alpha = set()
    for raw_tok in cell_text.split():
        tok = normalize_code(raw_tok)
        if not tok:
            continue
        if is_valid_ge_code(tok, allow_numeric=False):
            tu = tok.upper()
            if tu not in seen_alpha:
                seen_alpha.add(tu)
                alpha_skus.append(tok)
        elif re.fullmatch(r"\d{5,7}", tok):
            num_codes.append(tok)
        elif not PRICE_RE.search(tok):
            extras.append(tok)

    if alpha_skus:
        return alpha_skus, num_codes, extras
    if allow_numeric and num_codes:
        return [num_codes[0]], num_codes[1:], extras
    return [], num_codes, extras


def extract_spans(page):
    spans = []
    d = page.get_text("dict")
    for b in d.get("blocks", []):
        if b.get("type") != 0:
            continue
        for l in b.get("lines", []):
            for s in l.get("spans", []):
                txt = clean_ws(s.get("text", ""))
                if not txt or txt in ("GE", "Industrial Solutions", "®", "™"):
                    continue
                x0, y0, x1, y1 = s["bbox"]
                if y0 > 790 and re.fullmatch(r"\d{1,3}", txt):
                    continue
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


def cluster_by_y(spans, tol=3.2):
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


def infer_taxonomy(page_title: str, sub_title: str, code: str):
    blob = f"{page_title} {sub_title} {code}".lower()
    up = code.upper()

    if "variador" in blob or "af-6" in blob or "af6" in blob or "arrancador" in blob or "astat" in blob or up.startswith("6K"):
        fam = "Arrancadores Suaves ASTAT" if ("astat" in blob or "arrancador" in blob) else "Variadores de Velocidad Serie AF-6"
        ser = "ASTAT S / ASTAT XT" if "astat" in blob else "Serie AF-6 (AF-60 LP / AF-650 GP / AF-600 FP)"
        return "Accionamientos y Variadores", fam, ser

    if any(k in blob for k in ("pulsanter", "serie p9", "lámpara", "lampara", "ba9s", "piloto", "pulsador", "selector")):
        return "Unidades de Mando y Señalización", "Pulsantería y Pilotos Luminosos Serie P9", "Serie P9 GE"

    if any(k in blob for k in ("caja de montaje", "cajas de montaje", "fix-o-rail", "abaco", "armario", "quixtra", "tablero", "envolvente")):
        fam = "Cajas Modulares Fix-o-Rail / Abaco" if ("fix-o-rail" in blob or "abaco" in blob) else "Armarios y Celdas Quixtra 630"
        ser = "Fix-o-Rail / Abaco" if ("fix-o-rail" in blob or "abaco" in blob) else "Quixtra 630 / Tableros GE"
        return "Celdas de Protección", fam, ser

    if any(k in blob for k in ("contactor", "contax", "minicontactor", "serie m", "serie cl", "serie ck", "cscn", "relé", "rele", "efficor", "guardamotor", "surion", "entellipro", "nmv")):
        if "guardamotor" in blob or "surion" in blob or "entellipro" in blob:
            return "Maniobra y Control Industrial", "Guardamotores y Protección de Motores Surion", "Surion / EntelliPro GE"
        if "relé" in blob or "rele" in blob or "efficor" in blob or "nmv" in blob:
            return "Maniobra y Control Industrial", "Relés Térmicos Efficor y Relés Electrónicos", "Efficor / Serie D y NMV"
        return "Maniobra y Control Industrial", "Contactores y Minicontactores CL / CK / M / Contax", "Contactores GE CL / CK / M"

    # Protección y Distribución Eléctrica
    if "record plus" in blob or "record sl" in blob or "caja moldeada" in blob:
        ser = "Record Plus" if "record plus" in blob else "Record SL"
        return "Protección y Distribución Eléctrica", f"Interruptores de Caja Moldeada {ser}", f"{ser} GE"
    if "entelliguard" in blob or "bastidor abierto" in blob:
        return "Protección y Distribución Eléctrica", "Interruptores de Potencia Bastidor Abierto", "EntelliGuard GE"
    if "portafusible" in blob or "dilos" in blob or "fulos" in blob or "seccionador" in blob or up.startswith("SF"):
        return "Protección y Distribución Eléctrica", "Seccionadores Dilos/Fulos y Portafusibles SF", "Dilos / Fulos / Serie SF"
    if "horario" in blob or "galax" in blob or "classic" in blob:
        return "Protección y Distribución Eléctrica", "Interruptores Horarios Classic y Galax", "Classic / Galax GE"
    if "diferencial" in blob:
        return "Protección y Distribución Eléctrica", "Interruptores Diferenciales Riel DIN", "Redline / DMS GE"
    if "unibis" in blob:
        return "Protección y Distribución Eléctrica", "Interruptores Modulares Unibis Riel DIN", "Unibis GE"
    if "dms" in blob:
        return "Protección y Distribución Eléctrica", "Interruptores Modulares DMS Riel DIN", "Línea DMS GE"
    return "Protección y Distribución Eléctrica", "Interruptores Modulares Redline Riel DIN", "Redline / GT25 / G45 / G60 / G100 GE"


def infer_application(bl: str) -> str:
    if bl == "Accionamientos y Variadores":
        return "Arranque suave, variación de frecuencia y control de velocidad en motores trifásicos de bombas, ventiladores y maquinaria industrial."
    if bl == "Maniobra y Control Industrial":
        return "Maniobra, conmutación, protección térmica y arranque seguro de motores eléctricos en tableros de control industrial."
    if bl == "Unidades de Mando y Señalización":
        return "Mando, señalización luminosa y control de operación en tableros y pupitres industriales."
    if bl == "Celdas de Protección":
        return "Alojamiento, distribución secundaria y protección mecánica/IP de aparamenta modular e industrial."
    return "Protección contra sobrecargas, cortocircuitos, fallas a tierra y seccionamiento en distribución eléctrica comercial e industrial."


def normalize_ge_col_key(lbl: str) -> str:
    low = clean_ws(lbl).lower()
    if "cat #" in low or "cat#" in low or "cat. no" in low:
        return "CatNo"
    if "código ge" in low or "codigo ge" in low:
        return "CodigoGE"
    if low == "modelo" or "modelo" in low:
        return "Modelo"
    if "referencia" in low:
        return "Referencia"
    if "corriente" in low or "in (" in low or "intensidad" in low:
        return "CorrienteNominal"
    if "empaque" in low or "embalaje" in low:
        return "Empaque"
    if "polo" in low:
        return "Polos"
    if "bobina" in low or "tensión" in low or "tension" in low or "alimentación" in low:
        return "TensionAlimentacion"
    if "potencia" in low or "hp" in low or "kw" in low:
        return "Potencia"
    if "grado ip" in low or low == "ip":
        return "GradoIP"
    if "descrip" in low:
        return "Descripcion"
    if "fusible" in low:
        return "Fusible"
    if "contactos" in low:
        return "ContactosAuxiliares"
    cleaned = re.sub(r"[^A-Za-z0-9ÁÉÍÓÚáéíóúÑñ]+", "", lbl.title())
    return cleaned[:35] or "Especificacion"


def parse_ge_catalog(pdf_path: str):
    doc = pymupdf.open(pdf_path)
    records = []
    n_pages = len(doc)

    # Empezar desde página 6 (índice 5) después de portada/índices
    for pno in range(5, n_pages):
        page = doc[pno]
        spans = extract_spans(page)
        if not spans:
            continue

        # Título principal de página (y 65..125, sz >= 12.5)
        top_titles = [s for s in spans if 60 <= s["y0"] <= 130 and s["size"] >= 12.5 and s["x0"] < 400]
        title_rows = cluster_by_y(top_titles, tol=4.5)
        page_title = clean_ws(" - ".join(clean_ws(" ".join(s["text"] for s in r[1])) for r in title_rows[:2]))

        # Localizar anclas de encabezados de tabla ("Cat #", "Cat. No.", "Modelo", "Código GE", "Referencia")
        hdr_anchors = []
        for s in spans:
            low = s["text"].lower()
            if s["size"] <= 9.2 and s["y0"] >= 135 and (
                low in ("cat #", "cat#", "cat. no.", "cat. no", "modelo", "código ge", "codigo ge", "referencia")
            ):
                hdr_anchors.append(s)

        if not hdr_anchors:
            continue

        # Agrupar anclas por banda y (una tabla puede tener Cat # y Código GE en la misma banda y)
        anchor_bands = []
        hdr_anchors.sort(key=lambda s: (s["y0"], s["x0"]))
        for a in hdr_anchors:
            if not anchor_bands or abs(a["y0"] - anchor_bands[-1][0]["y0"]) > 22.0:
                anchor_bands.append([a])
            else:
                anchor_bands[-1].append(a)

        for b_idx, band in enumerate(anchor_bands):
            y_ref = sum(a["y0"] for a in band) / len(band)
            y_hdr_top = y_ref - 28.0
            y_hdr_bot = max(a["y1"] for a in band) + 14.0
            next_band_y = (anchor_bands[b_idx + 1][0]["y0"] - 30.0) if b_idx + 1 < len(anchor_bands) else 795.0

            # Buscar subtítulo de serie/familia inmediatamente arriba de la tabla (sz >= 10.5)
            sub_cands = [
                s for s in spans
                if 132 <= s["y0"] < y_ref - 10
                and s["size"] >= 10.0
                and not PRICE_RE.search(s["text"])
            ]
            sub_rows = cluster_by_y(sub_cands, tol=4.0)
            sub_title = clean_ws(" ".join(s["text"] for s in sub_rows[-1][1])) if sub_rows else page_title

            # Construir columnas desde spans de encabezado dentro de [y_hdr_top, y_hdr_bot]
            hdr_spans = [
                s for s in spans
                if y_hdr_top <= s["y0"] <= y_hdr_bot and s["size"] <= 8.8
                and not s["text"].startswith(("•", "*"))
            ]
            # Evitar absorber la primera fila de datos (si hay un código válido GE dentro de [y_ref+10, y_hdr_bot])
            hdr_spans_clean = []
            max_anchor_y1 = max(a["y1"] for a in band)
            for s in hdr_spans:
                if s["y0"] > max_anchor_y1 + 8.5 and is_valid_ge_code(normalize_code(s["text"]), allow_numeric=True):
                    # Ya empezaron los datos -> ajustar y_hdr_bot antes de esta fila
                    y_hdr_bot = min(y_hdr_bot, s["y0"] - 1.0)
                    continue
                hdr_spans_clean.append(s)

            hdr_spans = [s for s in hdr_spans_clean if s["y0"] <= y_hdr_bot]
            hdr_spans.sort(key=lambda s: (s["x0"], s["y0"]))

            cols = []
            for sp in hdr_spans:
                placed = False
                for c in cols:
                    if abs(sp["xc"] - c["xc"]) <= 18.0 or (sp["x0"] <= c["x1"] + 3 and sp["x1"] >= c["x0"] - 3):
                        c["texts"].append(sp["text"])
                        c["x0"] = min(c["x0"], sp["x0"])
                        c["x1"] = max(c["x1"], sp["x1"])
                        c["xc"] = (c["x0"] + c["x1"]) / 2.0
                        placed = True
                        break
                if not placed:
                    cols.append({"x0": sp["x0"], "x1": sp["x1"], "xc": sp["xc"], "texts": [sp["text"]]})
            cols.sort(key=lambda c: c["x0"])

            if not cols:
                continue

            col_keys = [normalize_ge_col_key(" ".join(c["texts"])) for c in cols]
            # Seleccionar columna primaria de SKU: CatNo > Modelo > Referencia > CodigoGE
            primary_ci = None
            ge_num_ci = None
            for pref in ("CatNo", "Modelo", "Referencia", "CodigoGE"):
                if pref in col_keys and primary_ci is None:
                    primary_ci = col_keys.index(pref)
            if "CodigoGE" in col_keys:
                ge_num_ci = col_keys.index("CodigoGE")

            if primary_ci is None:
                continue

            # Bordes por punto medio en X
            bounds = []
            for ci, c in enumerate(cols):
                bx0 = 20.0 if ci == 0 else (cols[ci - 1]["x1"] + c["x0"]) / 2.0
                bx1 = 565.0 if ci == len(cols) - 1 else (c["x1"] + cols[ci + 1]["x0"]) / 2.0
                bounds.append((bx0, bx1, col_keys[ci], clean_ws(" ".join(c["texts"]))))

            # Filas de datos debajo de y_hdr_bot
            body_spans = [
                s for s in spans
                if y_hdr_bot < s["y0"] < next_band_y
                and s["size"] <= 9.2
                and not PRICE_RE.search(s["text"])
                and not s["text"].startswith("(*)")
                and not s["text"].startswith("(**)")
            ]
            body_rows = cluster_by_y(body_spans, tol=3.0)

            cur_group_label = ""
            first_col_x0 = cols[0]["x0"]

            for _, r_spans in body_rows:
                # Etiqueta de grupo agrupada verticalmente a la izquierda de la primera columna (ej. "1 Polo Curva C", "Filamento")
                left_grp = [s["text"] for s in r_spans if s["x1"] < first_col_x0 - 8.0 and not s["text"].isdigit()]
                if left_grp:
                    grp_txt = clean_ws(" ".join(left_grp))
                    if len(grp_txt) >= 2 and len(grp_txt) <= 55:
                        cur_group_label = grp_txt

                cells = [""] * len(bounds)
                for sp in r_spans:
                    if sp["x1"] < first_col_x0 - 8.0:
                        continue
                    best_ci = min(range(len(bounds)), key=lambda ci: abs(sp["xc"] - cols[ci]["xc"]))
                    cells[best_ci] = clean_ws(cells[best_ci] + " " + sp["text"])

                allow_num = (col_keys[primary_ci] == "CodigoGE")
                skus, cell_num_codes, cell_extras = extract_skus_from_cell(cells[primary_ci], allow_numeric=allow_num)
                if not skus and ge_num_ci is not None and ge_num_ci != primary_ci:
                    skus, _, _ = extract_skus_from_cell(cells[ge_num_ci], allow_numeric=True)
                    cell_num_codes = []
                    cell_extras = []
                if not skus:
                    continue

                base_specs = {}
                base_ge_code_val = ""
                for ci, val in enumerate(cells):
                    if not val:
                        continue
                    k_norm, k_raw = bounds[ci][2], bounds[ci][3]
                    if ci == primary_ci:
                        continue
                    if k_norm == "CodigoGE":
                        base_ge_code_val = normalize_code(val)
                        if base_ge_code_val:
                            base_specs["CodigoGE"] = base_ge_code_val
                    elif k_norm == "Empaque":
                        base_specs["Empaque"] = val
                    else:
                        base_specs[k_norm] = val

                if cur_group_label:
                    base_specs["VariantePolosGrupo"] = cur_group_label
                if cell_extras:
                    extra_str = strip_prices(" ".join(cell_extras))
                    if extra_str:
                        base_specs["ParametroCelda"] = extra_str

                for sku_idx, code_raw in enumerate(skus):
                    code_clean = code_raw.upper()
                    specs = dict(base_specs)
                    ge_code_val = base_ge_code_val
                    if not ge_code_val and cell_num_codes:
                        ge_code_val = cell_num_codes[min(sku_idx, len(cell_num_codes) - 1)]
                        specs["CodigoGE"] = ge_code_val

                    bl, fam, ser = infer_taxonomy(page_title, f"{sub_title} {cur_group_label}", code_clean)

                    # Nombre técnico limpio y descriptivo
                    title_prefix = sub_title or page_title or fam
                    if page_title and sub_title and sub_title.lower() not in page_title.lower() and len(page_title) < 48:
                        title_prefix = f"{page_title} - {sub_title}"

                    spec_highlights = [
                        str(v) for k, v in specs.items()
                        if k not in ("CodigoGE", "Empaque", "VariantePolosGrupo") and len(str(v)) <= 24
                    ]
                    attrs = ([cur_group_label] if cur_group_label else []) + spec_highlights[:3]
                    attr_str = ", ".join(attrs)
                    name_full = f"{title_prefix}"
                    if attr_str:
                        name_full += f" ({attr_str})"
                    if "general electric" not in name_full.lower() and " ge" not in name_full.lower():
                        name_full += " General Electric"
                    name_full += f" ({code_clean})"
                    if len(name_full) > 175:
                        name_full = name_full[:172].rsplit(" ", 1)[0] + "..."

                    desc_parts = [f"{title_prefix} General Electric ({ser})."]
                    if cur_group_label:
                        desc_parts.append(f"Configuración: {cur_group_label}.")
                    if ge_code_val:
                        desc_parts.append(f"Código GE: {ge_code_val}.")
                    spec_kv = ", ".join(f"{k}: {v}" for k, v in specs.items() if k not in ("CodigoGE", "VariantePolosGrupo"))
                    if spec_kv:
                        desc_parts.append(f"Parámetros: {spec_kv}.")
                    description = strip_prices(" ".join(desc_parts))
                    if len(description) > 450:
                        description = description[:447].rsplit(" ", 1)[0] + "..."

                    specs["CatalogoOrigen"] = f"Guía de Selección GE Industrial Solutions (Pág. {pno + 1})"

                    records.append({
                        "Brand": "General Electric",
                        "BusinessLine": bl,
                        "Family": fam,
                        "Series": ser,
                        "Code": code_clean,
                        "Name": strip_prices(name_full),
                        "Description": description,
                        "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                        "Application": infer_application(bl),
                        "_richness": len(specs) * 5 + len(description),
                    })

    doc.close()
    return records


def load_existing_non_ge_codes():
    if not os.path.exists(LOCAL_DB_PATH):
        return {}
    conn = sqlite3.connect(LOCAL_DB_PATH)
    cur = conn.cursor()
    cur.execute("SELECT UPPER(Code), Brand FROM ProductsCatalog WHERE Brand != 'General Electric';")
    res = {r[0]: r[1] for r in cur.fetchall()}
    conn.close()
    return res


def main():
    if not os.path.exists(GE_PDF_PATH):
        raise FileNotFoundError(f"No encontrado: {GE_PDF_PATH}")

    print("[FASE 1] Extrayendo catálogo oficial de General Electric ...", flush=True)
    raw = parse_ge_catalog(GE_PDF_PATH)

    dedup = {}
    dups = 0
    for rec in raw:
        cu = rec["Code"].upper()
        if cu not in dedup:
            dedup[cu] = rec
        else:
            dups += 1
            if rec["_richness"] > dedup[cu]["_richness"]:
                dedup[cu] = rec

    existing_other = load_existing_non_ge_codes()
    collisions_resolved = 0
    final_items = []
    seen_final = set()

    for cu, rec in dedup.items():
        rec.pop("_richness", None)
        orig_code = rec["Code"]
        if cu in existing_other:
            specs_d = json.loads(rec["TechnicalSpecs"])
            specs_d["CodigoOriginalGE"] = orig_code
            rec["TechnicalSpecs"] = json.dumps(specs_d, ensure_ascii=False)
            rec["Code"] = f"GE-{orig_code}"
            collisions_resolved += 1
        fu = rec["Code"].upper()
        if fu in seen_final:
            continue
        seen_final.add(fu)
        final_items.append(rec)

    price_hits = sum(
        1 for it in final_items
        if PRICE_RE.search(f"{it['Name']} {it['Description']} {it['TechnicalSpecs']} {it['Application']}")
    )

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(final_items, f, ensure_ascii=False, indent=2)

    print("\n[RESUMEN EXTRACCIÓN GENERAL ELECTRIC]")
    print(f"  Registros crudos              : {len(raw)}")
    print(f"  Duplicados fusionados         : {dups}")
    print(f"  Colisiones resueltas          : {collisions_resolved}")
    print(f"  TOTAL ÚNICOS GENERAL ELECTRIC : {len(final_items)}")
    print(f"  PriceHits                     : {price_hits}")

    print("\n[DISTRIBUCIÓN POR LÍNEA DE NEGOCIO]")
    for bl, c in Counter(x["BusinessLine"] for x in final_items).most_common():
        print(f"  - {bl}: {c}")

    print("\n[DISTRIBUCIÓN POR FAMILIA]")
    for fam, c in Counter(x["Family"] for x in final_items).most_common(15):
        print(f"  - {fam}: {c}")

    print("\n[MUESTRA DE 12 PRODUCTOS GENERAL ELECTRIC]")
    step = max(1, len(final_items) // 12)
    for s in final_items[::step][:12]:
        print(f"  [{s['Code']}] ({s['BusinessLine']} / {s['Family']}) -> {s['Name'][:95]}")


if __name__ == "__main__":
    main()
