#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Script portable (Windows/Linux) de poblado e indexación FTS5 para la Lista de Precios
oficial de Power ElectriMK (`catalog_pricelist_data.json`).
Agrega columnas Price, Stock y Unit si faltan y realiza UPSERT de los 13,869 productos
sin afectar los catálogos técnicos de fabricantes ni ChatHistory / Analytics.
"""

import json
import os
import sqlite3

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DATA_JSON_PATH = os.path.join(BASE_DIR, "catalog_pricelist_data.json")
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]


def load_pricelist():
    if not os.path.exists(DATA_JSON_PATH):
        raise FileNotFoundError(
            f"No existe {DATA_JSON_PATH}. Ejecute primero extract_pricelist_catalog.py."
        )
    with open(DATA_JSON_PATH, "r", encoding="utf-8") as f:
        raw_items = json.load(f)

    seen = {}
    for item in raw_items:
        cu = item["Code"].strip().upper()
        if cu in seen:
            continue
        item["Code"] = cu
        seen[cu] = item

    print("[CAPA 1 - VERIFICACIÓN LISTA DE PRECIOS EXCEL]")
    print(f"  Registros únicos listos para BD: {len(seen)}")
    return list(seen.values())


def ensure_pricing_columns(cur: sqlite3.Cursor):
    cur.execute("PRAGMA table_info(ProductsCatalog);")
    cols = {row[1] for row in cur.fetchall()}
    if "Price" not in cols:
        cur.execute("ALTER TABLE ProductsCatalog ADD COLUMN Price REAL DEFAULT 0.0;")
    if "Stock" not in cols:
        cur.execute("ALTER TABLE ProductsCatalog ADD COLUMN Stock INTEGER DEFAULT 0;")
    if "Unit" not in cols:
        cur.execute("ALTER TABLE ProductsCatalog ADD COLUMN Unit TEXT DEFAULT 'Unid.';")


def populate_database(db_path: str, products: list[dict]) -> bool:
    if not os.path.exists(db_path) or os.path.getsize(db_path) == 0:
        print(f"Omitiendo BD inexistente o vacía: {db_path}")
        return False

    print(f"\nProcesando BD: {db_path}")
    conn = sqlite3.connect(db_path)
    cur = conn.cursor()
    cur.execute("PRAGMA busy_timeout = 5000;")

    ensure_pricing_columns(cur)

    cur.execute("PRAGMA table_info(ProductsCatalog);")
    cols = {row[1] for row in cur.fetchall()}
    has_telemetry = "SearchCount" in cols and "LastQueriedAt" in cols

    cur.execute("SELECT name FROM sqlite_master WHERE type='table';")
    tables = {row[0] for row in cur.fetchall()}

    cur.execute("""
        SELECT UPPER(Code), Brand, BusinessLine, Family, Series, Name,
               Description, TechnicalSpecs, Application, Status,
               COALESCE(Price, 0.0), COALESCE(Stock, 0), COALESCE(Unit, 'Unid.')
        FROM ProductsCatalog;
    """)
    existing_map = {row[0]: row for row in cur.fetchall()}

    inserted = 0
    updated = 0
    unchanged = 0

    for p in products:
        code_u = p["Code"]
        specs_str = (
            p["TechnicalSpecs"]
            if isinstance(p["TechnicalSpecs"], str)
            else json.dumps(p["TechnicalSpecs"], ensure_ascii=False)
        )
        new_vals = (
            p["Brand"],
            p["BusinessLine"],
            p["Family"],
            p["Series"],
            p["Name"],
            p["Description"],
            specs_str,
            p["Application"],
            p["Status"],
            float(p["Price"]),
            int(p["Stock"]),
            p["Unit"],
        )

        if code_u in existing_map:
            old = existing_map[code_u]
            if old[1:] == new_vals:
                unchanged += 1
                continue
            cur.execute("""
                UPDATE ProductsCatalog
                SET Brand = ?,
                    BusinessLine = ?,
                    Family = ?,
                    Series = ?,
                    Name = ?,
                    Description = ?,
                    TechnicalSpecs = ?,
                    Application = ?,
                    Status = ?,
                    Price = ?,
                    Stock = ?,
                    Unit = ?
                WHERE UPPER(Code) = ?;
            """, (*new_vals, code_u))
            updated += 1
        else:
            if has_telemetry:
                cur.execute("""
                    INSERT INTO ProductsCatalog
                        (Brand, BusinessLine, Family, Series, Code, Name, Description,
                         TechnicalSpecs, Application, Status, SearchCount, Price, Stock, Unit)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, ?, ?, ?);
                """, (
                    p["Brand"], p["BusinessLine"], p["Family"], p["Series"], code_u,
                    p["Name"], p["Description"], specs_str, p["Application"], p["Status"],
                    float(p["Price"]), int(p["Stock"]), p["Unit"],
                ))
            else:
                cur.execute("""
                    INSERT INTO ProductsCatalog
                        (Brand, BusinessLine, Family, Series, Code, Name, Description,
                         TechnicalSpecs, Application, Status, Price, Stock, Unit)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?);
                """, (
                    p["Brand"], p["BusinessLine"], p["Family"], p["Series"], code_u,
                    p["Name"], p["Description"], specs_str, p["Application"], p["Status"],
                    float(p["Price"]), int(p["Stock"]), p["Unit"],
                ))
            inserted += 1

    if "Products_FTS" in tables:
        cur.execute("INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');")
    if "ProductsCatalog_fts" in tables:
        cur.execute("INSERT INTO ProductsCatalog_fts(ProductsCatalog_fts) VALUES('rebuild');")

    conn.commit()

    tot = cur.execute("SELECT COUNT(*) FROM ProductsCatalog;").fetchone()[0]
    priced = cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE COALESCE(Price, 0) > 0;").fetchone()[0]
    placeholder = cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE ABS(COALESCE(Price, 0) - 1.0) < 1e-6;").fetchone()[0]
    fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0] if "Products_FTS" in tables else -1
    fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0] if "ProductsCatalog_fts" in tables else -1
    chats = cur.execute("SELECT COUNT(*) FROM ChatHistory;").fetchone()[0] if "ChatHistory" in tables else 0
    analytics = cur.execute("SELECT COUNT(*) FROM ProductSearchAnalytics;").fetchone()[0] if "ProductSearchAnalytics" in tables else 0

    print(f"  -> Insertados: {inserted} | actualizados: {updated} | sin cambios: {unchanged}")
    print(f"  -> Totales BD: ProductsCatalog={tot} | ConPrecio={priced} | Placeholder$1={placeholder} | FTS={fts1}/{fts2} | Chats={chats} | Analytics={analytics}")
    conn.close()
    return True


def main():
    products = load_pricelist()
    processed = 0
    for db_path in DB_PATHS:
        if populate_database(db_path, products):
            processed += 1
    print(f"\nCompletado: {processed} bases de datos actualizadas con la Lista de Precios Excel.")


if __name__ == "__main__":
    main()
