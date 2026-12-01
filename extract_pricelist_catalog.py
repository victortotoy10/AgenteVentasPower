#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor para la lista oficial de precios de Power ElectriMK:
  Catalogos/listaPrecios/LISTA DE PRECIO ACTUAL SEP.xlsx

Reglas críticas:
- Conserva PVP Lista (sin IVA) y Stock referencial por SKU interno.
- Protege contra precios de relleno ($1.00): todo ítem con PVP <= 0 o PVP == 1.00
  se marca con Price = 0.0 y PrecioEstado = 'Consultar con asesor' para evitar
  cotizaciones erróneas de equipos industriales costosos.
- Revisa colisiones contra códigos ya existentes en agente_ventas.db.
"""

import json
import os
import re
import sqlite3
from collections import Counter
import openpyxl

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
XLSX_PATH = os.path.join(
    BASE_DIR, "Catalogos", "listaPrecios", "LISTA DE PRECIO ACTUAL SEP.xlsx"
)
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_pricelist_data.json")
LOCAL_DB_PATH = os.path.join(BASE_DIR, "agente_ventas.db")

BRAND_RULES = [
    ("SCHNEIDER", "Schneider Electric"),
    ("SIEMENS", "Siemens"),
    ("FLUKE", "Fluke"),
    ("HUBBELL", "Hubbell"),
    ("SYLVANIA", "Sylvania"),
    ("BELDEN", "Belden"),
    ("BRADY", "Brady"),
    ("DANFOSS", "Danfoss"),
    ("DEWALT", "DeWalt"),
    ("WEIDMULLER", "Weidmuller"),
    ("LEGRAND", "Legrand"),
    ("BTICINO", "Bticino"),
    ("CHINT", "Chint"),
    ("EATON", "Eaton"),
    ("PHILIPS", "Philips"),
    ("LANPRO", "Lanpro"),
    ("KLEMSAN", "Klemsan"),
    ("CENTELSA", "Centelsa"),
    ("ELECTROCABLE", "Electrocable"),
    ("INCABLE", "Incable"),
    ("MEAN WELL", "Mean Well"),
    ("GENERAL ELECTRIC", "General Electric"),
]


def clean_ws(text) -> str:
    if text is None:
        return ""
    return re.sub(r"\s+", " ", str(text)).strip()


def infer_brand(desc_upper: str) -> str:
    if re.search(r"\b3M\b", desc_upper):
        return "3M"
    if re.search(r"\bABB\b", desc_upper):
        return "ABB"
    if re.search(r"\bAPC\b", desc_upper):
        return "APC"
    if re.search(r"\bWEG\b", desc_upper):
        return "WEG"
    if re.search(r"\bGE\b", desc_upper):
        return "General Electric"
    for kw, brand in BRAND_RULES:
        if kw in desc_upper:
            return brand
    return "Power ElectriMK"


def infer_application(linea: str, grupo: str) -> str:
    low = f"{linea} {grupo}".lower()
    if "ilumin" in low or "led" in low:
        return "Iluminación comercial, industrial y residencial de alta eficiencia."
    if "conductor" in low or "cable" in low or "pletina" in low:
        return "Conducción y acometidas de energía eléctrica, fuerza, control y telecomunicaciones."
    if "herramienta" in low:
        return "Instalación, montaje, mantenimiento eléctrico y obra técnica industrial."
    if "media tensi" in low or "soterr" in low or "celda" in low:
        return "Infraestructura eléctrica en media tensión, redes de distribución y subestaciones."
    return "Suministro eléctrico comercial e industrial para tableros, protecciones, maniobra y canalización."


def load_existing_codes() -> set[str]:
    if not os.path.exists(LOCAL_DB_PATH):
        return set()
    conn = sqlite3.connect(LOCAL_DB_PATH)
    cur = conn.cursor()
    cur.execute(
        "SELECT UPPER(Code) FROM ProductsCatalog WHERE COALESCE(Series, '') != 'Lista PVP Power ElectriMK';"
    )
    res = {r[0] for r in cur.fetchall() if r[0]}
    conn.close()
    return res


def main():
    if not os.path.exists(XLSX_PATH):
        raise FileNotFoundError(f"No existe el archivo Excel: {XLSX_PATH}")

    wb = openpyxl.load_workbook(XLSX_PATH, read_only=True, data_only=True)
    ws = wb["Hoja1"]

    existing_non_pl = load_existing_codes()
    seen_codes = set()
    items = []
    placeholder_count = 0
    collisions = 0

    for row_idx, row in enumerate(ws.iter_rows(values_only=True), 1):
        if row_idx <= 2:
            continue
        code_raw = clean_ws(row[0] if len(row) > 0 else "").upper()
        desc = clean_ws(row[1] if len(row) > 1 else "")
        stock_raw = row[2] if len(row) > 2 else 0
        pvp_raw = row[3] if len(row) > 3 else 0
        linea = clean_ws(row[4] if len(row) > 4 else "") or "General"
        grupo = clean_ws(row[5] if len(row) > 5 else "") or "General"

        if not code_raw or not desc:
            continue

        code = code_raw
        if code in existing_non_pl:
            code = f"PEMK-{code_raw}"
            collisions += 1
        if code in seen_codes:
            continue
        seen_codes.add(code)

        try:
            stock = max(0, int(round(float(stock_raw or 0))))
        except (TypeError, ValueError):
            stock = 0

        try:
            pvp = float(pvp_raw or 0.0)
        except (TypeError, ValueError):
            pvp = 0.0

        is_placeholder = pvp <= 0.0 or abs(pvp - 1.0) < 1e-6
        if is_placeholder:
            price = 0.0
            placeholder_count += 1
        else:
            price = round(pvp, 4)

        brand = infer_brand(desc.upper())
        specs = {
            "Origen": "Lista Oficial PVP Power ElectriMK",
            "CodigoInterno": code_raw,
            "Linea": linea,
            "Grupo": grupo,
            "StockReferencial": stock,
            "PrecioListaPVP": round(pvp, 4) if not is_placeholder else 0.0,
            "PrecioEstado": "Consultar con asesor" if is_placeholder else "PVP Lista (sin IVA)",
        }

        price_note = (
            "Precio bajo consulta con asesora."
            if is_placeholder
            else f"PVP lista referencial (sin IVA): ${price:.2f} USD."
        )
        description = f"{desc}. Línea: {linea}, Grupo: {grupo}. Stock referencial: {stock} Unid. {price_note}"

        items.append(
            {
                "Brand": brand,
                "BusinessLine": linea,
                "Family": grupo,
                "Series": "Lista PVP Power ElectriMK",
                "Code": code,
                "Name": desc,
                "Description": description,
                "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                "Application": infer_application(linea, grupo),
                "Status": "Disponible" if stock > 0 else "Bajo Pedido",
                "Price": price,
                "Stock": stock,
                "Unit": "Unid.",
            }
        )

    wb.close()

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(items, f, ensure_ascii=False, indent=2)

    priced = sum(1 for x in items if x["Price"] > 0)
    with_stock = sum(1 for x in items if x["Stock"] > 0)
    print("[RESUMEN EXTRACCIÓN LISTA DE PRECIOS EXCEL]")
    print(f"  Total únicos extraídos   : {len(items)}")
    print(f"  Con PVP válido (> $0)    : {priced}")
    print(f"  Placeholder $1 anulados  : {placeholder_count}")
    print(f"  Con Stock > 0            : {with_stock}")
    print(f"  Colisiones resueltas     : {collisions}")
    print("\n[TOP 12 MARCAS DETECTADAS]")
    for b, c in Counter(x["Brand"] for x in items).most_common(12):
        print(f"  - {b}: {c}")


if __name__ == "__main__":
    main()
