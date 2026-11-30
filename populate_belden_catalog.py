#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Script portable (Windows/Linux) de poblado e indexación FTS5 del Catálogo Global
Belden (incluyendo Hirschmann y Lumberg Automation) en las bases SQLite de AgenteVentasPower.

Fuente:
- catalog_belden_data.json (generado por build_belden_catalog.py desde
  los 55 snapshots oficiales de https://catalog.belden.com/)

Manejo estricto de duplicados e integridad:
- Capa 1 (en memoria): Normalización de códigos en mayúsculas y verificación de unicidad.
- Capa 2 (en SQLite): Verificación de colisiones contra otras marcas antes de escribir,
  detección dinámica de esquema (con/sin SearchCount y LastQueriedAt), UPSERT preservando
  Id / SearchCount / LastQueriedAt / CreatedAt, y reconstrucción obligatoria de los índices
  FTS5 (`Products_FTS` y `ProductsCatalog_fts`).
"""

import json
import os
import sqlite3

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DATA_JSON_PATH = os.path.join(BASE_DIR, "catalog_belden_data.json")
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]


def load_and_deduplicate_belden():
    if not os.path.exists(DATA_JSON_PATH):
        raise FileNotFoundError(
            f"No existe {DATA_JSON_PATH}. Ejecute primero build_belden_catalog.py."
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

    print("[CAPA 1 - VERIFICACIÓN EN MEMORIA BELDEN]")
    print(f"  Registros cargados desde JSON: {len(raw_items)}")
    print(f"  Duplicados detectados en JSON: {len(dups)}")
    print(f"  Total productos únicos Belden listos para BD: {len(seen)}")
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
        if code_u in existing_map and existing_map[code_u][1] != "Belden":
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
                "Belden", p["BusinessLine"], p["Family"], p["Series"], p["Name"],
                p["Description"], specs_str, p["Application"], "Disponible"
            )
            if old[1:] == new_vals:
                unchanged += 1
                continue
            cur.execute("""
                UPDATE ProductsCatalog
                SET Brand = 'Belden',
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
        elif has_telemetry:
            cur.execute("""
                INSERT INTO ProductsCatalog (
                    Brand, BusinessLine, Family, Series, Code, Name,
                    Description, TechnicalSpecs, Application, Status, SearchCount, LastQueriedAt
                ) VALUES ('Belden', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible', 0, NULL);
            """, (
                p["BusinessLine"], p["Family"], p["Series"], p["Code"],
                p["Name"], p["Description"], specs_str, p["Application"]
            ))
            inserted += 1
        else:
            cur.execute("""
                INSERT INTO ProductsCatalog (
                    Brand, BusinessLine, Family, Series, Code, Name,
                    Description, TechnicalSpecs, Application, Status
                ) VALUES ('Belden', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible');
            """, (
                p["BusinessLine"], p["Family"], p["Series"], p["Code"],
                p["Name"], p["Description"], specs_str, p["Application"]
            ))
            inserted += 1

    # Eliminar filas obsoletas/basura previas de Belden que ya no están en catalog_belden_data.json
    valid_codes = {p["Code"].strip().upper() for p in products}
    obsolete = [code_u for code_u, row in existing_map.items() if row[1] == "Belden" and code_u not in valid_codes]
    for code_u in obsolete:
        cur.execute("DELETE FROM ProductsCatalog WHERE Brand = 'Belden' AND UPPER(Code) = ?;", (code_u,))

    conn.commit()
    print(f"  Resultado Belden -> Insertados: {inserted}, Actualizados: {updated}, Sin cambios: {unchanged}, Depurados: {len(obsolete)}", flush=True)

    if "Products_FTS" in tables:
        cur.execute("INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');")
    if "ProductsCatalog_fts" in tables:
        cur.execute("INSERT INTO ProductsCatalog_fts(ProductsCatalog_fts) VALUES('rebuild');")
    conn.commit()

    cur.execute("SELECT COUNT(*) FROM ProductsCatalog;")
    c_cat = cur.fetchone()[0]
    c_fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0] if "Products_FTS" in tables else c_cat
    c_fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0] if "ProductsCatalog_fts" in tables else c_cat

    cur.execute("SELECT Brand, COUNT(*) FROM ProductsCatalog GROUP BY Brand ORDER BY Brand;")
    brand_counts = cur.fetchall()

    print(f"  Integridad -> ProductsCatalog: {c_cat} | Products_FTS: {c_fts1} | ProductsCatalog_fts: {c_fts2}")
    print(f"  Marcas ({len(brand_counts)}): {brand_counts}")
    conn.close()

    if not (c_cat == c_fts1 == c_fts2):
        raise RuntimeError(f"DESFASE FTS en {db_path}: {c_cat} vs {c_fts1} vs {c_fts2}")
    return True


def main():
    clean_products = load_and_deduplicate_belden()

    ok_count = 0
    for db_path in DB_PATHS:
        if populate_database(db_path, clean_products):
            ok_count += 1

    print(f"\nSincronización Belden completada con éxito en {ok_count}/{len(DB_PATHS)} bases de datos.")


if __name__ == "__main__":
    main()
