#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Poblador idempotente y seguro para incorporar `catalog_pdf_pricelists_data.json`
en SQLite (`ProductsCatalog` + `Products_FTS`), protegiendo todos los precios
ya existentes de `LISTA DE PRECIO ACTUAL SEP.xlsx` (solo actualiza precios en $0.00
o inserta SKUs nuevos).
"""

import argparse
import json
import os
import sqlite3

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DATA_JSON_PATH = os.path.join(BASE_DIR, "catalog_pdf_pricelists_data.json")
DEFAULT_DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]


def load_items() -> list[dict]:
    if not os.path.exists(DATA_JSON_PATH):
        raise FileNotFoundError(
            f"No existe {DATA_JSON_PATH}. Ejecute primero extract_pdf_pricelists.py."
        )
    with open(DATA_JSON_PATH, "r", encoding="utf-8") as f:
        items = json.load(f)
    print(f"[CARGA JSON PDF] {len(items)} productos leídos desde {os.path.basename(DATA_JSON_PATH)}")
    return items


def ensure_columns(cur: sqlite3.Cursor):
    cur.execute("PRAGMA table_info(ProductsCatalog);")
    cols = {row[1] for row in cur.fetchall()}
    for col_name, alter_sql in [
        ("Price", "ALTER TABLE ProductsCatalog ADD COLUMN Price REAL DEFAULT 0.0;"),
        ("Stock", "ALTER TABLE ProductsCatalog ADD COLUMN Stock INTEGER DEFAULT 0;"),
        ("Unit", "ALTER TABLE ProductsCatalog ADD COLUMN Unit TEXT DEFAULT 'Unid.';"),
        ("PriceUpdatedAt", "ALTER TABLE ProductsCatalog ADD COLUMN PriceUpdatedAt DATETIME;"),
    ]:
        if col_name not in cols:
            cur.execute(alter_sql)


def populate_database(db_path: str, items: list[dict]) -> bool:
    if not os.path.exists(db_path) or os.path.getsize(db_path) == 0:
        print(f"Omitiendo BD inexistente o vacía: {db_path}")
        return False

    print(f"\nProcesando BD: {db_path}")
    conn = sqlite3.connect(db_path)
    cur = conn.cursor()
    cur.execute("PRAGMA busy_timeout = 5000;")
    ensure_columns(cur)

    cur.execute("SELECT name FROM sqlite_master WHERE type='table';")
    tables = {row[0] for row in cur.fetchall()}

    cur.execute("""
        SELECT UPPER(Code), Id, COALESCE(Price, 0.0), COALESCE(Stock, 0), Brand
        FROM ProductsCatalog;
    """)
    existing_map = {row[0]: {"id": row[1], "price": float(row[2]), "stock": int(row[3]), "brand": row[4]} for row in cur.fetchall()}

    inserted = 0
    updated_zero_price = 0
    updated_base_sylvania = 0
    updated_stock_only = 0
    skipped_already_priced = 0

    for p in items:
        code_u = p["Code"].strip().upper()
        base_u = (p.get("BaseCode") or code_u).strip().upper()
        new_price = float(p["Price"])
        new_stock = int(p.get("Stock") or 0)
        is_multipack = bool(p.get("IsMultipack", False))
        source = p.get("Source", "")

        # 1. Coincidencia exacta por Code
        if code_u in existing_map:
            cur_row = existing_map[code_u]
            if cur_row["price"] <= 0.0 and new_price > 0.0:
                cur.execute(
                    """
                    UPDATE ProductsCatalog
                    SET Price = ?,
                        Stock = CASE WHEN ? > 0 THEN ? ELSE Stock END,
                        TechnicalSpecs = COALESCE(NULLIF(TechnicalSpecs, '{}'), ?),
                        PriceUpdatedAt = CURRENT_TIMESTAMP
                    WHERE Id = ?;
                    """,
                    (new_price, new_stock, new_stock, p["TechnicalSpecs"], cur_row["id"]),
                )
                cur_row["price"] = new_price
                if new_stock > 0:
                    cur_row["stock"] = new_stock
                updated_zero_price += 1
            elif cur_row["stock"] <= 0 and new_stock > 0:
                cur.execute(
                    "UPDATE ProductsCatalog SET Stock = ?, PriceUpdatedAt = COALESCE(PriceUpdatedAt, CURRENT_TIMESTAMP) WHERE Id = ?;",
                    (new_stock, cur_row["id"]),
                )
                cur_row["stock"] = new_stock
                updated_stock_only += 1
            else:
                skipped_already_priced += 1
            continue

        # 2. Para Sylvania unitario, enriquecer código base sin sufijo (-19/-36) si estaba en $0.00
        if (
            source == "sylvania_2026"
            and not is_multipack
            and base_u != code_u
            and base_u in existing_map
            and existing_map[base_u]["brand"] == "Sylvania"
            and existing_map[base_u]["price"] <= 0.0
        ):
            cur_row = existing_map[base_u]
            cur.execute(
                """
                UPDATE ProductsCatalog
                SET Price = ?,
                    TechnicalSpecs = ?,
                    PriceUpdatedAt = CURRENT_TIMESTAMP
                WHERE Id = ?;
                """,
                (new_price, p["TechnicalSpecs"], cur_row["id"]),
            )
            cur_row["price"] = new_price
            updated_base_sylvania += 1
            continue

        # 3. Insertar producto nuevo
        cur.execute(
            """
            INSERT INTO ProductsCatalog (
                Brand, BusinessLine, Family, Series, Code, Name,
                Description, TechnicalSpecs, Application, Status,
                Price, Stock, Unit, PriceUpdatedAt
            )
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, CURRENT_TIMESTAMP);
            """,
            (
                p["Brand"],
                p["BusinessLine"],
                p["Family"],
                p["Series"],
                code_u,
                p["Name"],
                p["Description"],
                p["TechnicalSpecs"],
                p["Application"],
                p["Status"],
                new_price,
                new_stock,
                p.get("Unit", "Unid."),
            ),
        )
        new_id = cur.lastrowid
        existing_map[code_u] = {"id": new_id, "price": new_price, "stock": new_stock, "brand": p["Brand"]}
        inserted += 1

    if "Products_FTS" in tables:
        cur.execute("INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');")

    conn.commit()

    cur.execute("SELECT COUNT(1), SUM(CASE WHEN Price > 0 THEN 1 ELSE 0 END) FROM ProductsCatalog;")
    total_cat, total_priced = cur.fetchone()
    total_fts = cur.execute("SELECT COUNT(1) FROM Products_FTS;").fetchone()[0] if "Products_FTS" in tables else total_cat
    conn.close()

    print(f"  -> Insertados nuevos:            {inserted}")
    print(f"  -> Actualizados (Price=0 -> PVP): {updated_zero_price}")
    print(f"  -> Actualizados Sylvania base:    {updated_base_sylvania}")
    print(f"  -> Solo Stock actualizado:        {updated_stock_only}")
    print(f"  -> Omitidos (ya tenían PVP):      {skipped_already_priced}")
    print(f"  -> Totales BD: Catalog={total_cat} | ConPrecio={total_priced} | FTS5={total_fts}")
    if total_cat != total_fts:
        raise RuntimeError(f"Desfase Catalog ({total_cat}) != FTS ({total_fts}) en {db_path}")
    return True


def main():
    parser = argparse.ArgumentParser(description="Poblar precios de PDFs en SQLite sin sobrescribir Excel.")
    parser.add_argument("--db", action="append", help="Ruta específica de SQLite a actualizar.")
    args = parser.parse_args()

    items = load_items()
    targets = args.db if args.db else DEFAULT_DB_PATHS
    updated_dbs = 0
    for db_path in targets:
        if populate_database(db_path, items):
            updated_dbs += 1
    print(f"\n[FINALIZADO] Bases actualizadas: {updated_dbs}")


if __name__ == "__main__":
    main()
