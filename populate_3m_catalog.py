#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Script portable (Windows/Linux) de poblado e indexación FTS5 del Catálogo Oficial 3M
(Tecnología de Abrasivos Industriales 2024) en las bases de datos SQLite de AgenteVentasPower.

Fuente:
- catalog_3m_data.json (generado por extract_3m_catalog.py desde
  Catalogos/3m/3m-asd-product-catalogue-2024-spain.pdf)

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
DATA_JSON_PATH = os.path.join(BASE_DIR, "catalog_3m_data.json")
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]


def load_and_deduplicate_3m():
    if not os.path.exists(DATA_JSON_PATH):
        raise FileNotFoundError(
            f"No existe {DATA_JSON_PATH}. Ejecute primero extract_3m_catalog.py."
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

    print("[CAPA 1 - VERIFICACIÓN EN MEMORIA 3M]")
    print(f"  Registros cargados desde JSON: {len(raw_items)}")
    print(f"  Duplicados detectados en JSON: {len(dups)}")
    print(f"  Total productos únicos 3M listos para BD: {len(seen)}")
    return list(seen.values())


def populate_database(db_path: str, products: list[dict]) -> bool:
    if not os.path.exists(db_path) or os.path.getsize(db_path) == 0:
        print(f"Omitiendo BD inexistente o vacía: {db_path}")
        return False

    print(f"\nProcesando BD: {db_path}")
    conn = sqlite3.connect(db_path)
    cur = conn.cursor()

    # Detectar esquema dinámico (BDs antiguas de bin/Debug o bin/Release pueden no tener telemetría)
    cur.execute("PRAGMA table_info(ProductsCatalog);")
    cols = {row[1] for row in cur.fetchall()}
    has_telemetry = "SearchCount" in cols and "LastQueriedAt" in cols

    cur.execute("SELECT name FROM sqlite_master WHERE type='table';")
    tables = {row[0] for row in cur.fetchall()}

    # Capa 2: Verificar colisiones contra otras marcas antes de escribir
    cur.execute("SELECT UPPER(Code), Brand FROM ProductsCatalog;")
    existing_map = {row[0]: row[1] for row in cur.fetchall()}

    collisions = []
    for p in products:
        code_u = p["Code"].strip().upper()
        if code_u in existing_map and existing_map[code_u] != "3M":
            collisions.append((p["Code"], existing_map[code_u]))

    if collisions:
        conn.close()
        raise RuntimeError(
            f"COLISIÓN DE CÓDIGOS CON OTRA MARCA DETECTADA en {db_path}: {collisions[:10]}"
        )

    inserted = 0
    updated = 0

    for p in products:
        code_u = p["Code"].strip().upper()
        specs_str = (
            p["TechnicalSpecs"]
            if isinstance(p["TechnicalSpecs"], str)
            else json.dumps(p["TechnicalSpecs"], ensure_ascii=False)
        )
        if code_u in existing_map:
            # Preservar Id, SearchCount, LastQueriedAt y CreatedAt
            cur.execute("""
                UPDATE ProductsCatalog
                SET Brand = '3M',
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
                ) VALUES ('3M', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible', 0, NULL);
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
                ) VALUES ('3M', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible');
            """, (
                p["BusinessLine"], p["Family"], p["Series"], p["Code"],
                p["Name"], p["Description"], specs_str, p["Application"]
            ))
            inserted += 1

    conn.commit()
    print(f"  Resultado 3M -> Insertados: {inserted}, Actualizados: {updated}")

    # Reconstruir índices FTS5 presentes
    if "Products_FTS" in tables:
        cur.execute("INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');")
    if "ProductsCatalog_fts" in tables:
        cur.execute("INSERT INTO ProductsCatalog_fts(ProductsCatalog_fts) VALUES('rebuild');")
    conn.commit()

    # Validación de integridad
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
    clean_products = load_and_deduplicate_3m()

    ok_count = 0
    for db_path in DB_PATHS:
        if populate_database(db_path, clean_products):
            ok_count += 1

    print(f"\nSincronización 3M completada con éxito en {ok_count}/{len(DB_PATHS)} bases de datos.")


if __name__ == "__main__":
    main()
