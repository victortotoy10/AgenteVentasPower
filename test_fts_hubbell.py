#!/usr/bin/env python3
# -*- coding: utf-8 -*-
import os
import re
import sqlite3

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
from collections import Counter
dup_keys = [k for k, v in Counter(k.lower() for k in keys).items() if v > 1]
print(f"SearchSynonyms total keys: {len(keys)} | Duplicate keys: {dup_keys}")
assert not dup_keys, f"Duplicate dictionary keys found: {dup_keys}"

# 2. Verify all existing databases match in counts and FTS indexes
existing_dbs = [p for p in DB_PATHS if os.path.exists(p) and os.path.getsize(p) > 0]
assert existing_dbs, "No non-empty SQLite databases found to verify!"
primary_rel_paths = {"agente_ventas.db", os.path.join("publish", "agente_ventas.db")}
for p in existing_dbs:
    rel = os.path.relpath(p, BASE_DIR)
    conn = sqlite3.connect(p)
    cur = conn.cursor()
    cur.execute("SELECT name FROM sqlite_master WHERE type='table';")
    tables = {r[0] for r in cur.fetchall()}
    cur.execute("SELECT COUNT(*) FROM ProductsCatalog;")
    c_cat = cur.fetchone()[0]
    c_fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0] if "Products_FTS" in tables else c_cat
    c_fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0] if "ProductsCatalog_fts" in tables else c_cat
    cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE Brand = 'Hubbell';")
    c_hub = cur.fetchone()[0]
    cur.execute("SELECT COUNT(DISTINCT Brand) FROM ProductsCatalog;")
    c_brands = cur.fetchone()[0]
    conn.close()
    print(f"DB {rel} -> Total={c_cat}, Products_FTS={c_fts1}, ProductsCatalog_fts={c_fts2}, Hubbell={c_hub}, Brands={c_brands}")
    assert c_cat == c_fts1 == c_fts2
    assert c_hub == 293
    if rel in primary_rel_paths:
        assert c_cat == 2459 and c_brands == 9, f"Primary DB {rel} mismatch: total={c_cat}, brands={c_brands}"

# 3. Test FTS5 queries on Products_FTS and ProductsCatalog_fts
fts_db_path = os.path.join(BASE_DIR, "publish", "agente_ventas.db")
if not (os.path.exists(fts_db_path) and os.path.getsize(fts_db_path) > 0):
    fts_db_path = os.path.join(BASE_DIR, "agente_ventas.db")
conn = sqlite3.connect(fts_db_path)
cur = conn.cursor()

queries = [
    "hubbell twist-lock 30A",
    "HBL5262",
    "gfci hospitalario hubbell",
    "pin and sleeve 100A hubbell",
    "seccionador 15kV chance hubbell",
    "desconectador circuit-lock 60A",
    "grapa linea viva hubbell",
    "malla kellems",
    "ponchadora versa-crimp",
    "supresor spikeshield 132kA",
]

print("\n=== PRUEBAS FTS5 HUBBELL (Products_FTS & ProductsCatalog_fts) ===")
for q in queries:
    tokens = [t for t in re.split(r"[\s\-/]+", q) if len(t) >= 2]
    expr = " AND ".join(f'"{t}"*' for t in tokens)
    cur.execute("""
        SELECT p.Code, p.Name, p.Brand, p.BusinessLine
        FROM Products_FTS f
        JOIN ProductsCatalog p ON p.Id = f.rowid
        WHERE Products_FTS MATCH ?
        ORDER BY rank
        LIMIT 2;
    """, (expr,))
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
    assert any(row[2] == "Hubbell" for row in r1), f"No Hubbell result in Products_FTS for {q}"

conn.close()
print("\nTODAS LAS PRUEBAS FTS5 Y VALIDACIONES DE DICCIONARIO PASARON EXITOSAMENTE.")
