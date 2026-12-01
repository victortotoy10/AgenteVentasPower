#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Script portable (Windows/Linux) de poblado e indexación FTS5 del Catálogo Web
Oficial DANFOSS en las bases SQLite de AgenteVentasPower (stdlib puro).

Fuente:
- catalog_danfoss_data.json (generado por build_danfoss_catalog.py a partir de los
  113 snapshots oficiales de store.danfoss.com/es/es y powersource.danfoss.com).

Manejo estricto de duplicados e integridad:
- Capa 1 (en memoria): Normalización de códigos en mayúsculas y verificación de unicidad.
- Capa 2 (en SQLite): Verificación de colisiones contra otras marcas antes de escribir,
  detección dinámica de esquema (con/sin SearchCount y LastQueriedAt), UPSERT omitiendo
  filas sin cambios, preservación de Id / SearchCount / LastQueriedAt / CreatedAt, y
  reconstrucción obligatoria de índices FTS5 (`Products_FTS` y `ProductsCatalog_fts`).
"""

import json
import os
import sqlite3

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DATA_JSON_PATH = os.path.join(BASE_DIR, "catalog_danfoss_data.json")
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]


def load_and_deduplicate_danfoss():
    if not os.path.exists(DATA_JSON_PATH):
        raise FileNotFoundError(
            f"No existe {DATA_JSON_PATH}. Ejecute primero build_danfoss_catalog.py."
        )
    with open(DATA_JSON_PATH, "r", encoding="utf-8") as f:
        raw_items = json.load(f)

    seen = {}
    dups = []
    for item in raw_items:
        code_u = item["Code"].strip().upper()
        if code_u in seen:
            dups.append(code_u)
            continue
        item["Code"] = item["Code"].strip()
        seen[code_u] = item

    print("[CAPA 1 - VERIFICACIÓN EN MEMORIA DANFOSS]")
    print(f"  Registros cargados desde JSON: {len(raw_items)}")
    print(f"  Duplicados detectados en JSON: {len(dups)}")
    print(f"  Total productos únicos Danfoss listos para BD: {len(seen)}")
    return list(seen.values())


def populate_database(db_path: str, products: list[dict]) -> bool:
    if not os.path.exists(db_path) or os.path.getsize(db_path) == 0:
        print(f"Omitiendo BD inexistente o vacía: {db_path}")
        return False

    print(f"\nProcesando BD: {db_path}")
    conn = sqlite3.connect(db_path)
    cur = conn.cursor()

    cur.execute("PRAGMA table_info(ProductsCatalog);")
    cols = {row[1] for row in cur.fetchall()}
    has_telemetry = "SearchCount" in cols and "LastQueriedAt" in cols

    cur.execute("SELECT name FROM sqlite_master WHERE type='table';")
    tables = {row[0] for row in cur.fetchall()}

    # Capa 2: Verificar colisiones contra otras marcas antes de escribir
    cur.execute("""
        SELECT UPPER(Code), Brand, BusinessLine, Family, Series, Name,
               Description, TechnicalSpecs, Application, Status
        FROM ProductsCatalog;
    """)
    existing_map = {}
    for row in cur.fetchall():
        existing_map[row[0]] = row

    collisions = []
    for p in products:
        code_u = p["Code"].strip().upper()
        if code_u in existing_map and existing_map[code_u][1] != "Danfoss":
            collisions.append((p["Code"], existing_map[code_u][1]))

    if collisions:
        conn.close()
        raise RuntimeError(
            f"COLISIÓN DE CÓDIGOS CON OTRA MARCA DETECTADA en {db_path}: {collisions[:10]}"
        )

    inserted = 0
    updated = 0
    unchanged = 0

    for p in products:
        code_u = p["Code"].strip().upper()
        specs_str = (
            p["TechnicalSpecs"]
            if isinstance(p["TechnicalSpecs"], str)
            else json.dumps(p["TechnicalSpecs"], ensure_ascii=False)
        )
        if code_u in existing_map:
            old = existing_map[code_u]
            new_vals = (
                "Danfoss", p["BusinessLine"], p["Family"], p["Series"], p["Name"],
                p["Description"], specs_str, p["Application"], "Disponible"
            )
            if old[1:] == new_vals:
                unchanged += 1
                continue
            cur.execute("""
                UPDATE ProductsCatalog
                SET Brand = 'Danfoss',
                    BusinessLine = ?,
                    Family = ?,
                    Series = ?,
                    Name = ?,
                    Description = ?,
                    TechnicalSpecs = ?,
                    Application = ?,
                    Status = 'Disponible'
                WHERE UPPER(Code) = ?;
            """, (
                p["BusinessLine"], p["Family"], p["Series"], p["Name"],
                p["Description"], specs_str, p["Application"], code_u
            ))
            updated += 1
        else:
            if has_telemetry:
                cur.execute("""
                    INSERT INTO ProductsCatalog
                        (Brand, BusinessLine, Family, Series, Code, Name, Description,
                         TechnicalSpecs, Application, Status, SearchCount)
                    VALUES ('Danfoss', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible', 0);
                """, (
                    p["BusinessLine"], p["Family"], p["Series"], p["Code"],
                    p["Name"], p["Description"], specs_str, p["Application"]
                ))
            else:
                cur.execute("""
                    INSERT INTO ProductsCatalog
                        (Brand, BusinessLine, Family, Series, Code, Name, Description,
                         TechnicalSpecs, Application, Status)
                    VALUES ('Danfoss', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible');
                """, (
                    p["BusinessLine"], p["Family"], p["Series"], p["Code"],
                    p["Name"], p["Description"], specs_str, p["Application"]
                ))
            inserted += 1

    # Reconstruir índices FTS5 existentes
    if "Products_FTS" in tables:
        cur.execute("INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');")
    if "ProductsCatalog_fts" in tables:
        cur.execute("INSERT INTO ProductsCatalog_fts(ProductsCatalog_fts) VALUES('rebuild');")

    conn.commit()

    cur.execute("SELECT COUNT(*) FROM ProductsCatalog;")
    total_cat = cur.fetchone()[0]
    cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE Brand = 'Danfoss';")
    total_danfoss = cur.fetchone()[0]
    cur.execute("SELECT COUNT(DISTINCT Brand) FROM ProductsCatalog;")
    total_brands = cur.fetchone()[0]
    fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0] if "Products_FTS" in tables else -1
    fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0] if "ProductsCatalog_fts" in tables else -1
    chats = cur.execute("SELECT COUNT(*) FROM ChatHistory;").fetchone()[0] if "ChatHistory" in tables else 0
    analytics = cur.execute("SELECT COUNT(*) FROM ProductSearchAnalytics;").fetchone()[0] if "ProductSearchAnalytics" in tables else 0

    print(
        f"  -> Danfoss insertados: {inserted} | actualizados: {updated} | sin cambios: {unchanged}"
    )
    print(
        f"  -> Totales BD: ProductsCatalog={total_cat} | Danfoss={total_danfoss} | Marcas={total_brands} | "
        f"Products_FTS={fts1} | ProductsCatalog_fts={fts2} | Chats={chats} | Analytics={analytics}"
    )

    conn.close()
    return True


def main():
    products = load_and_deduplicate_danfoss()
    processed = 0
    for db_path in DB_PATHS:
        if populate_database(db_path, products):
            processed += 1
    print(f"\nCompletado: {processed} bases de datos actualizadas con catálogo oficial Danfoss.")


if __name__ == "__main__":
    main()
