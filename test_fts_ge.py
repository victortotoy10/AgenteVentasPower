#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Suite de verificación integral para GENERAL ELECTRIC (portable Windows/Linux, stdlib puro):
1. Valida `AgentePower/DatabaseService.cs` -> 0 claves duplicadas en `SearchSynonyms` (514 claves).
2. Verifica paridad en las 5 bases SQLite locales (16 marcas, 1,065 GE, FTS5 reconstruido).
3. Verifica 0 precios y JSON válido en `TechnicalSpecs` de General Electric.
4. Ejecuta 15 consultas reales FTS5 cubriendo todas las familias del catálogo GE.
"""

import json
import os
import re
import sqlite3
import unicodedata

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]
CS_PATH = os.path.join(BASE_DIR, "AgentePower", "DatabaseService.cs")

PRICE_RE = re.compile(r"[$€]|\b(?:precio|tarifa|price|msrp|usd|mxn|eur|iva)\b", re.IGNORECASE)


def strip_accents(text: str) -> str:
    return "".join(
        c for c in unicodedata.normalize("NFD", text) if unicodedata.category(c) != "Mn"
    )


def load_synonyms():
    with open(CS_PATH, "r", encoding="utf-8") as f:
        src = f.read()
    m = re.search(r"SearchSynonyms\s*=\s*new\([^)]*\)\s*\{(.*?)\n\s*\};", src, re.DOTALL)
    if not m:
        raise RuntimeError("No se pudo localizar SearchSynonyms en DatabaseService.cs")
    block = m.group(1)
    entries = re.findall(r'\{\s*"([^"]+)"\s*,\s*\[([^\]]*)\]\s*\}', block)
    seen = set()
    dups = []
    syn_map = {}
    for key, vals_raw in entries:
        kl = key.lower()
        if kl in seen:
            dups.append(kl)
        seen.add(kl)
        vals = re.findall(r'"([^"]+)"', vals_raw)
        syn_map[kl] = vals
    return syn_map, dups


def simulate_db_search(conn: sqlite3.Connection, query: str, syn_map: dict, limit: int = 6):
    cur = conn.cursor()
    q_clean = query.strip()
    if len(q_clean) >= 4 and " " not in q_clean:
        cur.execute(
            "SELECT Brand, Code, Name FROM ProductsCatalog WHERE UPPER(Code) = UPPER(?) LIMIT 1;",
            (q_clean,),
        )
        row = cur.fetchone()
        if row:
            return [row]

    raw_tokens = [
        t for t in re.split(r"[ ,.;?!()\"'\-/\\]+", q_clean.lower()) if len(t) >= 2
    ][:8]
    fts_parts = []
    for tok in raw_tokens:
        tok_norm = strip_accents(tok)
        syns = syn_map.get(tok_norm) or syn_map.get(tok)
        if syns:
            terms = [f'"{s}"' if ("-" in s or " " in s) else f"{s}*" for s in syns]
            fmt_tok = f'"{tok}"' if ("-" in tok or " " in tok) else f"{tok}*"
            terms.insert(0, fmt_tok)
            fts_parts.append("(" + " OR ".join(terms) + ")")
        else:
            fts_parts.append(f'"{tok}"' if ("-" in tok or " " in tok) else f"{tok}*")

    match_q = " OR ".join(fts_parts)
    cur.execute(
        """
        SELECT p.Brand, p.Code, p.Name
        FROM Products_FTS f
        JOIN ProductsCatalog p ON p.Id = f.rowid
        WHERE Products_FTS MATCH ?
        ORDER BY rank ASC, COALESCE(p.SearchCount, 0) DESC
        LIMIT ?;
        """,
        (match_q, limit),
    )
    return cur.fetchall()


def main():
    syn_map, dups = load_synonyms()
    print(f"[1] SearchSynonyms: {len(syn_map)} claves únicas | Duplicados: {len(dups)}")
    if dups:
        raise AssertionError(f"Claves duplicadas en SearchSynonyms: {dups}")
    if len(syn_map) != 514:
        raise AssertionError(f"Se esperaban 514 claves únicas en SearchSynonyms, se obtuvieron {len(syn_map)}")

    print("\n[2] Verificando paridad e integridad en las 5 bases SQLite locales:")
    baselines = []
    for db_path in DB_PATHS:
        assert os.path.exists(db_path), f"Falta BD: {db_path}"
        conn = sqlite3.connect(db_path)
        cur = conn.cursor()
        tot = cur.execute("SELECT COUNT(*) FROM ProductsCatalog;").fetchone()[0]
        ge_cnt = cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE Brand='General Electric';").fetchone()[0]
        brands_cnt = cur.execute("SELECT COUNT(DISTINCT Brand) FROM ProductsCatalog;").fetchone()[0]
        fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0]
        fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0]
        baselines.append((tot, ge_cnt, brands_cnt, fts1, fts2))
        print(f"  - {os.path.relpath(db_path, BASE_DIR)}: Total={tot} | GE={ge_cnt} | Marcas={brands_cnt} | FTS={fts1}/{fts2}")
        assert tot == fts1 == fts2, f"Desfase FTS en {db_path}"
        assert brands_cnt == 16, f"Se esperaban 16 marcas, encontradas {brands_cnt}"
        conn.close()

    assert len(set(baselines)) == 1, f"Falta paridad entre bases de datos: {baselines}"

    print("\n[3] Auditando registros General Electric (0 precios, códigos limpios, JSON válido):")
    conn = sqlite3.connect(DB_PATHS[0])
    cur = conn.cursor()
    cur.execute("SELECT Code, Name, Description, TechnicalSpecs, Application FROM ProductsCatalog WHERE Brand='General Electric';")
    rows = cur.fetchall()
    price_hits = 0
    bad_json = 0
    bad_codes = []
    for code, name, desc, specs, app in rows:
        cu = code.upper()
        if (
            code.endswith(".")
            or code.startswith(".")
            or "VAC" in cu
            or "VDC" in cu
            or len(code) > 22
            or re.match(r"^\d+(?:[.,]\d+)?-\d+(?:[.,]\d+)?A[A-Z]", cu)
            or re.match(r"^FIJ[OA][A-Z]{2,}", cu)
            or re.search(r"/\d{2,3}\d{6}$", cu)
        ):
            bad_codes.append(code)
        try:
            d = json.loads(specs)
            specs_txt = " ".join(str(v) for v in d.values())
        except Exception:
            bad_json += 1
            specs_txt = specs or ""
        blob = f"{name} {desc} {specs_txt} {app}"
        if PRICE_RE.search(blob):
            price_hits += 1

    print(f"  Registros GE auditados={len(rows)} | BadCodes={len(bad_codes)} | BadJSON={bad_json} | PriceHits={price_hits}")
    assert bad_codes == [], f"Códigos sucios en General Electric: {bad_codes[:10]}"
    assert bad_json == 0 and price_hits == 0, "Fallo auditoría de limpieza General Electric"

    print("\n[4] Ejecutando 15 pruebas reales FTS5 cubriendo todas las familias de General Electric:")
    queries = [
        ("Redline GT25", "interruptor redline GT25 general electric"),
        ("DMS / Unibis", "interruptor modular unibis DMS general electric"),
        ("Portafusibles SF / Dilos", "portafusibles SF seccionador dilos general electric"),
        ("Cajas Fix-o-Rail / Abaco", "caja montaje fix-o-rail abaco general electric"),
        ("Horarios Classic / Galax", "interruptor horario galax classic general electric"),
        ("Caja moldeada Record Plus", "interruptor caja moldeada record plus general electric"),
        ("Caja moldeada Record SL", "interruptor record SL LDB LEE general electric"),
        ("Contactores CL/CK/M", "contactor CL CK minicontactor MC0 general electric"),
        ("Relés Efficor / Serie RT", "serie RT efficor diferencial RD5 general electric"),
        ("Guardamotores Surion", "guardamotor surion GPS1B general electric"),
        ("Arrancadores ASTAT", "arrancador suave ASTAT XT general electric"),
        ("Variadores AF-650", "variador velocidad AF-6 AF-650 GP general electric"),
        ("Pulsantería P9 / BA9s", "pulsanteria serie P9 lampara BA9s general electric"),
        ("Código exacto GT25", "GT252C0.5"),
        ("Código exacto CSCN", "CSCN55A312N"),
    ]
    for label, q in queries:
        hits = simulate_db_search(conn, q, syn_map, limit=6)
        ge_hits = [h for h in hits if h[0] == "General Electric"]
        top_str = ", ".join(f"{h[1]} ({h[0]})" for h in hits[:3])
        print(f"  * [{label}] '{q}' -> {len(hits)} hits ({len(ge_hits)} GE) | Top: {top_str}")
        assert len(ge_hits) >= 1, f"Sin resultados General Electric para '{q}'"

    conn.close()
    print("\nPASS: Todas las validaciones y consultas FTS5 de General Electric aprobaron correctamente.")


if __name__ == "__main__":
    main()
