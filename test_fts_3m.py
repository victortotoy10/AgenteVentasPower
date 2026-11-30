#!/usr/bin/env python3
# -*- coding: utf-8 -*-
import os
import re
import sqlite3
from collections import Counter

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]

# 1. Verify no duplicate keys in SearchSynonyms of DatabaseService.cs
with open(os.path.join(BASE_DIR, "AgentePower", "DatabaseService.cs"), "r", encoding="utf-8") as f:
    cs_src = f.read()

m = re.search(r"SearchSynonyms\s*=\s*new\(.*?\)\s*\{(.*?)\};", cs_src, re.S)
keys = re.findall(r'\{\s*"([^"]+)"\s*,', m.group(1))
dup_keys = [k for k, v in Counter(k.lower() for k in keys).items() if v > 1]
print(f"SearchSynonyms total keys: {len(keys)} | Duplicate keys: {dup_keys}")
assert not dup_keys, f"Duplicate dictionary keys found: {dup_keys}"

# 2. Verify all existing databases match in counts, 3M records, no prices, and FTS indexes
existing_dbs = [p for p in DB_PATHS if os.path.exists(p) and os.path.getsize(p) > 0]
assert existing_dbs, "No non-empty SQLite databases found to verify!"
primary_rel_paths = {"agente_ventas.db", os.path.join("publish", "agente_ventas.db")}

for p in existing_dbs:
    rel = os.path.relpath(p, BASE_DIR)
    conn = sqlite3.connect(p)
    cur = conn.cursor()
    cur.execute("SELECT name FROM sqlite_master WHERE type='table';")
    tables = {r[0] for r in cur.fetchall()}
    c_cat = cur.execute("SELECT COUNT(*) FROM ProductsCatalog;").fetchone()[0]
    c_fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0] if "Products_FTS" in tables else c_cat
    c_fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0] if "ProductsCatalog_fts" in tables else c_cat
    c_3m = cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE Brand = '3M';").fetchone()[0]
    c_brands = cur.execute("SELECT COUNT(DISTINCT Brand) FROM ProductsCatalog;").fetchone()[0]
    c_prices = cur.execute("""
        SELECT COUNT(*) FROM ProductsCatalog
        WHERE Brand = '3M' AND (
            Name LIKE '%€%' OR Description LIKE '%€%' OR TechnicalSpecs LIKE '%€%'
            OR Name LIKE '%$%' OR Description LIKE '%$%'
        );
    """).fetchone()[0]
    conn.close()
    print(f"DB {rel} -> Total={c_cat}, Products_FTS={c_fts1}, ProductsCatalog_fts={c_fts2}, 3M={c_3m}, Brands={c_brands}, PriceHits={c_prices}")
    assert c_cat == c_fts1 == c_fts2
    assert c_3m == 1246
    assert c_prices == 0
    if rel in primary_rel_paths:
        assert c_cat == 3705 and c_brands == 10, f"Primary DB {rel} mismatch: total={c_cat}, brands={c_brands}"

# 3. Test 12 FTS5 queries on Products_FTS and ProductsCatalog_fts
fts_db_path = os.path.join(BASE_DIR, "publish", "agente_ventas.db")
if not (os.path.exists(fts_db_path) and os.path.getsize(fts_db_path) > 0):
    fts_db_path = os.path.join(BASE_DIR, "agente_ventas.db")

conn = sqlite3.connect(fts_db_path)
cur = conn.cursor()

queries = [
    "3M Cubitron 3 1182C 125mm",
    "7100308530",
    "disco de corte 3M 125mm",
    "disco de laminas 969F",
    "3M Xtract 775L",
    "3M Xtract 710W",
    "Scotch-Brite 7447 PRO",
    "disco Roloc 787C",
    "cepillo Bristle Scotch-Brite",
    "banda Trizact 237AA",
    "amoladora electrica 3M 1900W",
    "sistema de aspiracion Xtract 64159",
]

print("\n=== PRUEBAS FTS5 3M (Products_FTS & ProductsCatalog_fts) ===")
for q in queries:
    tokens = [t for t in re.split(r"[\s\-/]+", q) if len(t) >= 2]
    expr_and = " AND ".join(f'"{t}"*' for t in tokens)
    cur.execute("""
        SELECT p.Code, p.Name, p.Brand, p.BusinessLine
        FROM Products_FTS f
        JOIN ProductsCatalog p ON p.Id = f.rowid
        WHERE Products_FTS MATCH ?
        ORDER BY rank
        LIMIT 2;
    """, (expr_and,))
    r1 = cur.fetchall()
    if not r1:
        expr_or = " OR ".join(f'"{t}"*' for t in tokens)
        cur.execute("""
            SELECT p.Code, p.Name, p.Brand, p.BusinessLine
            FROM Products_FTS f
            JOIN ProductsCatalog p ON p.Id = f.rowid
            WHERE Products_FTS MATCH ?
            ORDER BY rank
            LIMIT 2;
        """, (expr_or,))
        r1 = cur.fetchall()

    cur.execute("""
        SELECT p.Code, p.Brand
        FROM ProductsCatalog_fts f
        JOIN ProductsCatalog p ON p.Id = f.rowid
        WHERE ProductsCatalog_fts MATCH ?
        ORDER BY rank
        LIMIT 2;
    """, (" OR ".join(f'"{t}"*' for t in tokens),))
    r2 = cur.fetchall()

    print(f"Consulta: '{q}'")
    for code, name, brand, bl in r1:
        print(f"  [Products_FTS]       -> [{brand}] {code} | {name} ({bl})")
    print(f"  [ProductsCatalog_fts]-> {r2}")
    assert any(row[2] == "3M" for row in r1), f"No 3M result in Products_FTS for {q}"

# 4. Distribution by BusinessLine & Family for 3M
print("\n=== DISTRIBUCIÓN 3M POR LÍNEA DE NEGOCIO ===")
for bl, cnt in cur.execute("""
    SELECT BusinessLine, COUNT(*)
    FROM ProductsCatalog
    WHERE Brand = '3M'
    GROUP BY BusinessLine
    ORDER BY COUNT(*) DESC;
""").fetchall():
    print(f"  {bl}: {cnt}")

conn.close()
print("\nTODAS LAS PRUEBAS FTS5 DE 3M Y VALIDACIONES DE DICCIONARIO PASARON EXITOSAMENTE.")
