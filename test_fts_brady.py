#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Suite de verificación integral para el catálogo BRADY (portable Windows/Linux, stdlib puro):
1. Valida `AgentePower/DatabaseService.cs` -> 0 claves duplicadas en `SearchSynonyms` (360 claves esperadas).
2. Verifica paridad en las 5 bases SQLite locales (13 marcas, mismo total Brady, FTS5 reconstruido).
3. Verifica 0 precios ($, USD, MXN, EUR, €), 0 gibberish y JSON válido en `TechnicalSpecs` de Brady.
4. Ejecuta 15 consultas reales FTS5 replicando la lógica exacta de `DatabaseService.cs`
   cubriendo los 7 PDFs de Brady (candados LOTO, BBP85, M511, S3700, SPC, MRO LATAM, Wire & Cable).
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

PRICE_RE = re.compile(r"[$€]|\b(?:precio|price|usd|mxn|eur)\b", re.IGNORECASE)
GIBBERISH_RE = re.compile(r"[¶†ØÆûê¢£ß¨±¿¡¬¦¥¤§]{2,}|c°ë|ñëÆ|¢•í|”\"ê")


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


def simulate_db_search(conn: sqlite3.Connection, query: str, syn_map: dict, limit: int = 8):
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
    if len(syn_map) != 360:
        raise AssertionError(f"Se esperaban 360 claves únicas en SearchSynonyms, se obtuvieron {len(syn_map)}")

    print("\n[2] Verificando paridad e integridad en las 5 bases SQLite locales:")
    baselines = []
    for db_path in DB_PATHS:
        assert os.path.exists(db_path), f"Falta BD: {db_path}"
        conn = sqlite3.connect(db_path)
        cur = conn.cursor()
        tot = cur.execute("SELECT COUNT(*) FROM ProductsCatalog;").fetchone()[0]
        brady_cnt = cur.execute("SELECT COUNT(*) FROM ProductsCatalog WHERE Brand='Brady';").fetchone()[0]
        brands_cnt = cur.execute("SELECT COUNT(DISTINCT Brand) FROM ProductsCatalog;").fetchone()[0]
        fts1 = cur.execute("SELECT COUNT(*) FROM Products_FTS;").fetchone()[0]
        fts2 = cur.execute("SELECT COUNT(*) FROM ProductsCatalog_fts;").fetchone()[0]
        baselines.append((tot, brady_cnt, brands_cnt, fts1, fts2))
        print(f"  - {os.path.relpath(db_path, BASE_DIR)}: Total={tot} | Brady={brady_cnt} | Marcas={brands_cnt} | FTS={fts1}/{fts2}")
        assert tot == fts1 == fts2, f"Desfase FTS en {db_path}"
        assert brands_cnt == 13, f"Se esperaban 13 marcas, encontradas {brands_cnt}"
        conn.close()

    assert len(set(baselines)) == 1, f"Falta paridad entre bases de datos: {baselines}"

    print("\n[3] Auditando registros Brady (0 precios, 0 gibberish, JSON válido en TechnicalSpecs):")
    conn = sqlite3.connect(DB_PATHS[0])
    cur = conn.cursor()
    cur.execute("SELECT Code, Name, Description, TechnicalSpecs, Application FROM ProductsCatalog WHERE Brand='Brady';")
    rows = cur.fetchall()
    price_hits = 0
    gib_hits = 0
    bad_json = 0
    for code, name, desc, specs, app in rows:
        try:
            d = json.loads(specs)
            specs_txt = " ".join(str(v) for v in d.values())
        except Exception:
            bad_json += 1
            specs_txt = specs or ""
        blob = f"{name} {desc} {specs_txt} {app}"
        if PRICE_RE.search(blob):
            price_hits += 1
        if GIBBERISH_RE.search(blob):
            gib_hits += 1

    print(f"  Registros Brady auditados={len(rows)} | BadJSON={bad_json} | PriceHits={price_hits} | GibberishHits={gib_hits}")
    assert bad_json == 0 and price_hits == 0 and gib_hits == 0, "Fallo auditoría de limpieza Brady"

    print("\n[4] Ejecutando 15 pruebas reales FTS5 cubriendo los 7 PDFs de Brady:")
    queries = [
        ("Candados LOTO", "candado seguridad bloqueo loto brady"),
        ("Impresora M511", "impresora m511 bluetooth brady"),
        ("Impresora S3700", "impresora s3700 multicolor brady"),
        ("Impresora BBP85", "impresora bbp85 senalamientos brady"),
        ("Código exacto M21", "M21-750-427"),
        ("Vinilo B-595", "etiqueta vinilo B-595 brady"),
        ("PermaSleeve", "manga termocontraible permasleeve brady"),
        ("Ribbons R4300/R6000", "ribbon transferencia termica R4311 brady"),
        ("Poliéster/Poliimida THT", "etiqueta poliester poliimida THT brady"),
        ("Marcador tubería", "marcador tuberia flecha flujo brady"),
        ("Señalamiento arco eléctrico", "senal seguridad riesgo electrico arco brady"),
        ("Kit derrames SPC", "kit derrames absorbente spc brady"),
        ("Absorbente solo aceite SPC", "absorbente solo aceite toallas rollos spc"),
        ("Tarima antiderrame SPC", "tarima contencion derrames spc"),
        ("Código exacto B30", "B30C-500-595-WT"),
    ]
    for label, q in queries:
        hits = simulate_db_search(conn, q, syn_map, limit=5)
        brady_hits = [h for h in hits if h[0] == "Brady"]
        top_str = ", ".join(f"{h[1]} ({h[0]})" for h in hits[:3])
        print(f"  * [{label}] '{q}' -> {len(hits)} hits ({len(brady_hits)} Brady) | Top: {top_str}")
        assert len(brady_hits) >= 1, f"Sin resultados Brady para '{q}'"

    conn.close()
    print("\nPASS: Todas las validaciones y consultas FTS5 de Brady aprobaron correctamente.")


if __name__ == "__main__":
    main()
