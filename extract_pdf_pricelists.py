#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor de precisión basado en coordenadas (PyMuPDF) para los 2 PDFs en:
  Catalogos/listaPrecios/Lista de Precio  2026.pdf (Sylvania LED 2026)
  Catalogos/listaPrecios/STOCK ACTUALIZADO MATERIAL ELECTRICO.pdf (Marriott Sep 2026)

Genera catalog_pdf_pricelists_data.json listo para poblar SQLite sin tocar precios del Excel.
"""

import json
import os
import re
from collections import Counter
import pymupdf

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
PDF_DIR = os.path.join(BASE_DIR, "Catalogos", "listaPrecios")
PDF_SYLVANIA = os.path.join(PDF_DIR, "Lista de Precio  2026.pdf")
PDF_STOCK = os.path.join(PDF_DIR, "STOCK ACTUALIZADO MATERIAL ELECTRICO.pdf")
OUT_JSON = os.path.join(BASE_DIR, "catalog_pdf_pricelists_data.json")


def clean_space(text: str) -> str:
    return re.sub(r"\s+", " ", (text or "")).strip()


def clean_internal_notice(text: str) -> str:
    t = re.sub(r"PARA\s+USO\s+INTERNO.*", "", text, flags=re.IGNORECASE)
    t = re.sub(r"\bNO\s+COMPARTIR\b.*", "", t, flags=re.IGNORECASE)
    t = re.sub(r"\bUSO\s+INTERNO\b", "", t, flags=re.IGNORECASE)
    return clean_space(t)


def parse_price(text: str) -> float:
    cleaned = clean_space(text).replace("$", "").replace("USD", "")
    # Buscar últimos dígitos con 2 decimales
    matches = re.findall(r"(\d{1,3}(?:,\d{3})*[.,]\d{2}|\d+[.,]\d{2})", cleaned)
    if not matches:
        return 0.0
    val = matches[-1]
    if "," in val and "." not in val:
        val = val.replace(",", ".")
    else:
        val = val.replace(",", "")
    try:
        return round(float(val), 2)
    except ValueError:
        return 0.0


def extract_sylvania_pdf() -> list[dict]:
    if not os.path.exists(PDF_SYLVANIA):
        print(f"[AVISO] No encontrado: {PDF_SYLVANIA}")
        return []

    doc = pymupdf.open(PDF_SYLVANIA)
    results = []

    for pno, page in enumerate(doc):
        words = page.get_text("words")
        # Detectar encabezados de sección (texto en mayúsculas en x < 240 fuera de filas de tabla)
        by_y = {}
        for w in words:
            by_y.setdefault(round(w[1] / 3) * 3, []).append(w)

        section_markers = []
        current_family = "Lámparas e Iluminación LED"
        for yk, wlist in sorted(by_y.items()):
            line_words = sorted(wlist, key=lambda t: t[0])
            left_text = clean_space(" ".join(w[4] for w in line_words if w[0] < 240))
            if not left_text:
                continue
            if re.match(r"^[A-Z]\d{4,6}(?:-\d{1,3})?\b", left_text):
                continue
            if any(k in left_text.lower() for k in ("código", "codigo", "grava iva", "descripción", "temp.", "flujo", "potencia", "horas", "unidades", "precio")):
                continue
            if len(left_text) >= 4 and left_text.upper() == left_text and not left_text.isdigit():
                section_markers.append((yk, left_text))

        # Anclar filas por código de Sylvania en columna izquierda
        anchors = []
        for w in words:
            x0, y0, x1, y1, txt = w[0], w[1], w[2], w[3], w[4].strip()
            if x0 < 98 and re.match(r"^[A-Z]\d{4,6}(?:-\d{1,3})?$", txt):
                anchors.append(((y0 + y1) / 2.0, txt.upper()))
        anchors.sort(key=lambda t: t[0])

        for idx, (yc, code) in enumerate(anchors):
            y_top = (anchors[idx - 1][0] + yc) / 2.0 if idx > 0 and (yc - anchors[idx - 1][0]) < 24 else yc - 7.5
            y_bot = (yc + anchors[idx + 1][0]) / 2.0 if idx + 1 < len(anchors) and (anchors[idx + 1][0] - yc) < 24 else yc + 7.5

            active_secs = [s for sy, s in section_markers if sy < yc]
            series = active_secs[-1] if active_secs else "Sylvania LED"
            family = active_secs[-2] if len(active_secs) >= 2 else current_family

            rw = sorted([w for w in words if y_top <= (w[1] + w[3]) / 2.0 <= y_bot and w[0] >= 95], key=lambda t: (round(t[1] / 3), t[0]))
            desc = clean_space(" ".join(w[4] for w in rw if 95 <= w[0] < 262))
            base_dim = clean_space(" ".join(w[4] for w in rw if 262 <= w[0] < 305))
            temp_color = clean_space(" ".join(w[4] for w in rw if 305 <= w[0] < 338))
            voltage = clean_space(" ".join(w[4] for w in rw if 338 <= w[0] < 375))
            lumens = clean_space(" ".join(w[4] for w in rw if 375 <= w[0] < 406))
            watts = clean_space(" ".join(w[4] for w in rw if 406 <= w[0] < 436))
            life = clean_space(" ".join(w[4] for w in rw if 436 <= w[0] < 474))
            pack = clean_space(" ".join(w[4] for w in rw if 474 <= w[0] < 504))
            price_txt = clean_space(" ".join(w[4] for w in rw if w[0] >= 500))
            price = parse_price(price_txt)

            if price <= 0.0 or not desc:
                continue

            base_code = code.split("-")[0]
            is_multipack = bool(re.search(r"\b(cj\s*x\s*\d+|cajax\s*\d+|bl\s*x\s*\d+|x\s*[2-9]|pack)\b", desc, re.IGNORECASE))
            specs = {}
            if base_dim:
                specs["BaseODimension"] = base_dim
            if temp_color:
                specs["TempColor"] = temp_color
            if voltage:
                specs["Tension"] = voltage
            if lumens:
                specs["FlujoLuminosoLm"] = lumens
            if watts:
                specs["PotenciaW"] = watts
            if life:
                specs["HorasVida"] = life
            if pack:
                specs["UnidadesPorCaja"] = pack
            specs["Fuente"] = "Sylvania Lista 2026"

            full_name = desc if "sylvania" in desc.lower() else f"{desc} Sylvania"
            results.append({
                "Source": "sylvania_2026",
                "Code": code,
                "BaseCode": base_code,
                "IsMultipack": is_multipack,
                "Brand": "Sylvania",
                "BusinessLine": "Iluminación LED",
                "Family": family.title() if family.isupper() else family,
                "Series": series.title() if series.isupper() else series,
                "Name": full_name,
                "Description": f"{desc}. Serie {series}. Lista oficial Sylvania 2026.",
                "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                "Application": "Iluminación LED residencial, comercial e industrial",
                "Status": "Disponible",
                "Price": price,
                "Stock": 0,
                "Unit": "Unid.",
            })

    doc.close()
    return results


def infer_stock_brand_and_line(ref: str, desc: str, sec: str) -> tuple[str, str, str]:
    blob = f"{ref} {desc} {sec}".upper()
    if any(k in blob for k in ("SCHNEIDER", "TESYS", "ACTI9", "EASY9", "EASYPACT", "EZC", "LC1D", "LC1E", "GV2", "GV3", "GZ1E", "A9F", "LRD", "LRE", "XA2", "XAE2")):
        if any(k in blob for k in ("LC1", "TESYS", "GV2", "GV3", "GZ1E", "LRD", "LRE", "ARRANCADOR", "CONTACTOR", "GUARDAMOTOR", "RELE TERMICO", "PULSADOR", "PILOTO")):
            return "Schneider Electric", "Automatización de Procesos", "Control y Maniobra de Motores"
        return "Schneider Electric", "Distribución Eléctrica", "Interruptores y Protecciones"
    if any(k in blob for k in ("SIEMENS", "3TC", "3RT", "5SL", "3VA")):
        return "Siemens", "Automatización de Procesos", "Contactores y Protecciones"
    if any(k in blob for k in ("AVTEK", "SPC-")):
        return "Avtek", "Protección de Voltaje", "Protectores de Voltaje"
    if "DISPROEL" in blob:
        return "Disproel", "Calidad de Energía", "Corrección Factor de Potencia"
    if "ORION" in blob:
        return "Orion", "Respaldo de Energía", "UPS / Respaldo Eléctrico"
    if any(k in blob for k in ("AINI", "BANU", "CHATEL", " TII")):
        return "TII", "Aparatos Eléctricos", "Interruptores, Tomacorrientes y Placas"
    if "SDZ" in blob:
        return "SDZ", "Distribución Eléctrica", "Interruptores Termomagnéticos DIN"
    if "SENSOR" in blob or "MOVIMIENTO" in blob:
        return "Power ElectriMK", "Iluminación y Control", "Sensores de Movimiento"
    if "EMT" in blob or "TUBERIA" in blob or "GABINETE" in blob or "VARILLA" in blob:
        return "Power ElectriMK", "Canalización y Tableros", "Canalización, Tierras y Gabinetes"
    return "Power ElectriMK", "Material Eléctrico", "Suministros Eléctricos"


def extract_stock_pdf() -> list[dict]:
    if not os.path.exists(PDF_STOCK):
        print(f"[AVISO] No encontrado: {PDF_STOCK}")
        return []

    doc = pymupdf.open(PDF_STOCK)
    results = []
    unmatched_pvp_rows = 0

    for pno, page in enumerate(doc):
        words = page.get_text("words")
        by_y = {}
        for w in words:
            by_y.setdefault(round(w[1] / 3) * 3, []).append(w)

        section_markers = []
        for yk, wlist in sorted(by_y.items()):
            txt_line = clean_space(" ".join(w[4] for w in sorted(wlist, key=lambda t: t[0])))
            if "LINEA " in txt_line.upper() and not re.match(r"^[A-Z]\d{4,6}\b", txt_line):
                sec_clean = clean_internal_notice(txt_line)
                if sec_clean and "$" not in sec_clean:
                    section_markers.append((yk, sec_clean))

        # Anclar por código en x <= 64 o referencia si faltó código izquierdo pero hay fila de tabla
        anchors = []
        for w in words:
            x0, y0, x1, y1, txt = w[0], w[1], w[2], w[3], w[4].strip()
            if 15 <= x0 <= 64 and y0 > 120 and re.match(r"^[A-Z]\d{4,6}$", txt):
                anchors.append(((y0 + y1) / 2.0, txt.upper()))
        anchors.sort(key=lambda t: t[0])

        # Verificar si existen filas con PVP >= 520 que no tenían código izquierdo (ej. P8 página 8 EZC100H2015)
        pvp_ys = [
            ((w[1] + w[3]) / 2.0)
            for w in words
            if w[0] >= 550 and w[1] > 125 and re.match(r"^\d{1,3}(?:,\d{3})*\.\d{2}$", w[4].strip())
        ]
        for py in pvp_ys:
            if not any(abs(py - ay) <= 13.0 for ay, _ in anchors):
                # Intentar rescatar si existe referencia en x=[65,138] a esa misma Y
                ref_cands = [w[4].strip().upper() for w in words if 65 <= w[0] < 138 and abs((w[1] + w[3]) / 2.0 - py) <= 10.0]
                if ref_cands and re.match(r"^[A-Z0-9][A-Z0-9\-\./]{2,}$", ref_cands[0]):
                    anchors.append((py, f"__REF__{ref_cands[0]}"))
                else:
                    unmatched_pvp_rows += 1
        anchors.sort(key=lambda t: t[0])

        for idx, (yc, cod_raw) in enumerate(anchors):
            is_ref_only = cod_raw.startswith("__REF__")
            internal_code = "" if is_ref_only else cod_raw
            y_top = (anchors[idx - 1][0] + yc) / 2.0 if idx > 0 and (yc - anchors[idx - 1][0]) < 28 else yc - 10.5
            y_bot = (yc + anchors[idx + 1][0]) / 2.0 if idx + 1 < len(anchors) and (anchors[idx + 1][0] - yc) < 28 else yc + 10.5

            active_secs = [s for sy, s in section_markers if sy < yc]
            sec = active_secs[-1] if active_secs else "Material Eléctrico"

            rw = [w for w in words if y_top <= (w[1] + w[3]) / 2.0 <= y_bot]
            ref_parts = sorted([w for w in rw if 65 <= w[0] < 138], key=lambda t: (round(t[1] / 3), t[0]))
            desc_parts = sorted([w for w in rw if 172 <= w[0] < 322], key=lambda t: (round(t[1] / 3), t[0]))
            pack_parts = sorted([w for w in rw if 322 <= w[0] < 368], key=lambda t: t[0])
            disp_parts = sorted([w for w in rw if 432 <= w[0] < 466], key=lambda t: t[0])
            stock_act_parts = sorted([w for w in rw if 370 <= w[0] < 405], key=lambda t: t[0])
            pvp_parts = sorted([w for w in rw if 520 <= w[0] <= 615], key=lambda t: t[0])

            # Filtrar dentro de desc cualquier línea residual de sección ("LINEA ..." o "PARA USO INTERNO...")
            desc_words_clean = []
            by_y_desc = {}
            for w in desc_parts:
                by_y_desc.setdefault(round(w[1] / 3) * 3, []).append(w)
            for _, dwlist in sorted(by_y_desc.items()):
                ltxt = clean_space(" ".join(w[4] for w in dwlist))
                up = ltxt.upper()
                if up.startswith("LINEA ") or up.startswith("E LINEA ") or up.startswith("O LINEA ") or "USO INTERNO" in up or "NO COMPARTIR" in up:
                    continue
                desc_words_clean.append(ltxt)
            desc = clean_internal_notice(" ".join(desc_words_clean))
            # Quitar encabezado al final si vino pegado
            desc = re.sub(r"\bLINEA\s+(?:TESYS|EASY|AVTEK|DISPROEL|ORION|AINI|BANU|CHATEL)\b.*$", "", desc, flags=re.IGNORECASE).strip()

            ref = clean_space("".join(w[4] for w in ref_parts)).upper()
            ref = re.sub(r"\s+", "", ref)
            if is_ref_only and not ref:
                ref = cod_raw.replace("__REF__", "")

            # Elegir Code principal: Referencia de fábrica si es válida, si no Código Interno
            use_ref = bool(ref and len(ref) >= 3 and re.match(r"^[A-Z0-9][A-Z0-9\-\./_+]+$", ref))
            primary_code = ref if use_ref else internal_code
            if not primary_code:
                continue

            disp = 0
            for w in disp_parts + stock_act_parts:
                dtxt = w[4].replace(",", "").strip()
                if re.match(r"^\d+$", dtxt):
                    disp = int(dtxt)
                    break

            pvp = parse_price(" ".join(w[4] for w in pvp_parts))
            if pvp <= 0.0 or not desc:
                continue

            empaque = clean_space(" ".join(w[4] for w in pack_parts))
            brand, b_line, family = infer_stock_brand_and_line(primary_code, desc, sec)
            specs = {
                "Fuente": "Stock Material Eléctrico Sep 2026",
                "StockDisponible": disp,
            }
            if internal_code:
                specs["CodigoInterno"] = internal_code
            if ref:
                specs["ReferenciaFabrica"] = ref
            if empaque and re.match(r"^\d+$", empaque):
                specs["Empaque"] = empaque

            results.append({
                "Source": "stock_sep_2026",
                "Code": primary_code,
                "BaseCode": primary_code,
                "IsMultipack": False,
                "Brand": brand,
                "BusinessLine": b_line,
                "Family": family,
                "Series": clean_internal_notice(sec)[:80] if sec else family,
                "Name": desc,
                "Description": f"{desc}. Ref: {primary_code}.",
                "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                "Application": f"{family} ({brand})",
                "Status": "Disponible",
                "Price": pvp,
                "Stock": disp,
                "Unit": "Unid.",
            })

    doc.close()
    print(f"[STOCK PDF] Filas PVP no ancladas: {unmatched_pvp_rows}")
    return results


def main():
    sylv = extract_sylvania_pdf()
    stock = extract_stock_pdf()

    merged = {}
    for item in stock + sylv:
        code_u = item["Code"].strip().upper()
        item["Code"] = code_u
        if code_u not in merged:
            merged[code_u] = item
        else:
            # Conservar el que tenga Stock > 0 o descripción más larga
            prev = merged[code_u]
            if (item["Stock"] > prev["Stock"]) or (item["Stock"] == prev["Stock"] and len(item["Name"]) > len(prev["Name"])):
                merged[code_u] = item

    final_items = list(merged.values())

    # Validaciones de calidad
    bad_notices = [x["Code"] for x in final_items if "USO INTERNO" in (x["Name"] + x["Description"] + x["Series"]).upper() or "NO COMPARTIR" in (x["Name"] + x["Series"]).upper()]
    bad_prices = [x["Code"] for x in final_items if x["Price"] <= 0]

    with open(OUT_JSON, "w", encoding="utf-8") as f:
        json.dump(final_items, f, ensure_ascii=False, indent=2)

    brands = Counter(x["Brand"] for x in final_items)
    sources = Counter(x["Source"] for x in final_items)
    print(f"\n[EXTRACCIÓN COMPLETADA] Total únicos escritos en {OUT_JSON}: {len(final_items)}")
    print(f"  Por fuente: {dict(sources)}")
    print(f"  Por marca:  {dict(brands.most_common(15))}")
    print(f"  Validación -> Avisos internos residuales: {len(bad_notices)} | Precios <= 0: {len(bad_prices)}")
    if bad_notices:
        print("  ALERTA bad_notices:", bad_notices[:5])


if __name__ == "__main__":
    main()
