#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Extractor, deduplicador y curador técnico del Catálogo Oficial 3M España 2024
(Tecnología de Abrasivos Industriales - Catalogos/3m/3m-asd-product-catalogue-2024-spain.pdf).

Extrae:
1. Las fichas tabulares completas de las páginas 23-85 y 89-116 mediante análisis
   tipográfico y por coordenadas (x, y) de `pymupdf.get_text("dict")`, evitando las
   mezclas de texto multilínea de `find_tables()`.
2. Las tablas de códigos configurables de bandas (páginas 87-88), consolidando
   los 47 duplicados cruzados contra fichas completas (pp. 96, 100, 101) y conservando
   los códigos configurables exclusivos.
3. El producto visual destacado de la página 19 (`3M Xtract™ Cubitron™ II Disco de
   Malla 710W`), más los datos de rendimiento de las fichas visuales de `1182C` y `1187C`
   (págs. 6, 16-18).

Descarta automáticamente portadillas, índices y las Condiciones Generales de Venta
escaneadas en imagen (págs. 123-126). Garantiza cero precios en los registros.
"""

import json
import os
import re
import pymupdf

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
PDF_PATH = os.path.join(BASE_DIR, "Catalogos", "3m", "3m-asd-product-catalogue-2024-spain.pdf")
OUT_JSON_PATH = os.path.join(BASE_DIR, "catalog_3m_data.json")

SAP_RE = re.compile(r"^7[01]\d{8}$")
SKIP_PAGES = {57, 69, 70, 77, 81, 85, 103}

# Mapeo de aplicaciones desde las matrices visuales de las páginas 20-22 y 70
FAMILY_APPLICATIONS = {
    "Discos de fibra para desbaste": "Desbaste de alta remoción, desbarbado, eliminación de soldaduras, biselado y lijado pesado en acero al carbono, acero inoxidable y aleaciones.",
    "Discos de láminas": "Desbarbado, desbaste medio/pesado, matizado de cordones de soldadura y lijado en acero al carbono e inoxidable con acabado homogéneo.",
    "Discos de film": "Lijado de precisión, acabado técnico, recuperación de defectos y preparación de superficies en metal, madera, composites, lacas y carrocería.",
    "Discos de malla (Extracción de polvo)": "Lijado industrial de alto rendimiento libre de polvo en metal, madera, composites, masillas y preparación de pintura.",
    "Discos con soporte de tela": "Lijado agresivo de desbaste y desbarbado en madera dura, composites y metales ferrosos/no ferrosos.",
    "Discos con soporte de papel": "Lijado general de madera, imprimaciones, masillas, lacas, pintura, plásticos y metal ligero.",
    "Discos de material no tejido": "Limpieza de óxido/pintura/revestimientos, decapado, eliminación de rebabas ligeras, reacondicionamiento de superficies, matizado y soldaduras en acero y metal.",
    "Discos Roloc™ de cambio rápido": "Desbaste, desbarbado, limpieza, mezcla de cordones de soldadura y acabado en espacios reducidos o zonas de difícil acceso con cambio rápido.",
    "Discos de desbaste y de corte": "Corte limpio de perfiles, tubos, chapas y varillas; desbaste intensivo de soldaduras y preparación de bordes en acero inoxidable y acero al carbono.",
    "Ruedas y discos unitized y convoluted Scotch-Brite": "Desbarbado de precisión sin alterar tolerancias, limpieza, difuminado y acabado fino satinado o pulido en componentes metálicos.",
    "Cepillos y discos Bristle": "Limpieza de cordones de soldadura, decapado sin dañar el metal base, eliminación de recubrimientos, adhesivos y óxidos en geometrías irregulares.",
    "Cepillos de láminas": "Satinado, acabado decorativo, limpieza superficial y difuminado uniforme en piezas metálicas y perfiles.",
    "Rollos y hojas de material no tejido": "Limpieza superficial, matizado, acabado uniforme y acondicionamiento manual o con máquina orbital en metales, maderas y barnices.",
    "Pliegos para uso manual": "Acondicionamiento, matizado, limpieza fina y preparación manual de superficies entre manos de pintura o sobre acero inoxidable.",
    "Bandas abrasivas": "Desbaste cilíndrico o plano en estación fija, calibrado, eliminación de rebabas, biselado y acabado técnico de metales de alta dureza.",
    "Bandas de material no tejido": "Satinado, limpieza, desbarbado ligero, difuminado de marcas de grano y acabado final continuo en tubería y chapa metálica.",
    "Soportes y platos de soporte": "Fijación, refrigeración y transmisión uniforme de presión para discos de fibra, Hookit™ y Roloc™ en amoladoras y lijadoras.",
    "Máquinas neumáticas para operaciones de lijado": "Lijado industrial continuo orbital y rotorbital con extracción centralizada o autoaspiración en producción metálica, madera y composites.",
    "Amoladoras neumáticas y eléctricas": "Operaciones intensivas de desbaste, corte y preparación de soldaduras con alta potencia y bajas vibraciones.",
    "Sistemas de Aspiración": "Extracción industrial portátil de polvo con filtración HEPA conectada a lijadoras Xtract™ para mantener el entorno limpio.",
}

ACABADO_FAMILIES = {
    "Discos de material no tejido",
    "Ruedas y discos unitized y convoluted Scotch-Brite",
    "Cepillos y discos Bristle",
    "Cepillos de láminas",
    "Rollos y hojas de material no tejido",
    "Pliegos para uso manual",
    "Bandas de material no tejido",
}


def norm_text(s: str) -> str:
    if not s:
        return ""
    s = s.replace("\xa0", " ").replace("\u200b", "").replace("\t", " ")
    # Unir saltos suaves de palabra con guion al final de línea previa
    s = re.sub(r"\s+", " ", s).strip()
    return s


def join_wrapped_lines(lines: list[str]) -> str:
    if not lines:
        return ""
    out = lines[0].strip()
    for nxt in lines[1:]:
        nxt = nxt.strip()
        if not nxt:
            continue
        if out.endswith("-") and not out.endswith(" -") and len(out) >= 2 and out[-2].isalpha() and nxt[0].islower():
            out = out[:-1] + nxt
        else:
            out = f"{out} {nxt}"
    return re.sub(r"\s+", " ", out).strip()


def clean_title(s: str) -> str:
    s = norm_text(s)
    s = re.sub(r"\s+,", ",", s)
    return s


def clean_row_name(s: str) -> str:
    s = norm_text(s)
    s = re.sub(r"\s+,", ",", s)
    s = re.sub(r",\s*,+", ",", s)
    s = s.replace("Finoish", "Finish")
    s = s.strip(" ,")
    return s


def get_business_line(macro_section: str, family: str, model_name: str) -> str:
    if macro_section == "Máquinas y accesorios":
        return "Herramientas y Sistemas de Lijado Industrial"
    if family in ACABADO_FAMILIES or (
        "scotch-brite" in model_name.lower()
        and "decapado" in model_name.lower()
    ):
        return "Acabado y Acondicionamiento de Superficies"
    return "Abrasivos Industriales y Desbaste"


def detect_series(model_name: str, row_name: str, family: str) -> str:
    txt = f"{model_name} {row_name}"
    patterns = [
        r"(3M\s+Xtract™\s+Cubitron™\s+II(?:\s+[A-Z0-9]{3,5})?)",
        r"(3M\s+Xtract™(?:\s+[A-Z0-9]{3,5})?)",
        r"(Cubitron™\s*3(?:\s+[A-Z0-9]{3,6})?)",
        r"(Cubitron™\s*II(?:\s+[A-Z0-9]{3,6})?)",
        r"(Trizact™(?:\s+Hookit™)?(?:\s+[A-Z0-9]{3,6})?)",
        r"(Scotch-Brite™\s+Clean\s*(?:&|and)\s*Strip(?:\s+XT\s+Pro(?:\s+Extra\s+Cut)?)?)",
        r"(Scotch-Brite™\s+Surface\s+Conditioning(?:\s+[A-Z]{2})?)",
        r"(Scotch-Brite™\s+Light\s+Grinding\s*(?:&|and)\s*Blending)",
        r"(Scotch-Brite™\s+(?:Precision|Deburr\s+and\s+Finish\s+PRO|Unitized\s+EXL|Bristle(?:\s+[A-Z]{2}-[A-Z]{2})?|Cut\s*(?:&|and)\s*Polish|7447\s*PRO))",
        r"(Scotch-Brite™(?:\s+Roloc™)?)",
        r"(Roloc™(?:\s+[0-9]{3}[A-Z])?)",
        r"(Hookit™(?:\s+[0-9]{3}[A-Z])?)",
        r"(Serie\s+Élite)",
        r"(Silver)",
    ]
    for pat in patterns:
        m = re.search(pat, txt, re.IGNORECASE)
        if m:
            return re.sub(r"\s+", " ", m.group(1)).strip()
    # Fallback limpio al prefijo del modelo
    cleaned = re.sub(r"^3M™?\s*", "", model_name).strip()
    return cleaned[:48] if cleaned else family


def extract_specs(
    sap_code: str,
    row_name: str,
    model_name: str,
    family: str,
    series: str,
    minimo: str,
    uv: str,
    page_no: int,
    extra: dict | None = None,
) -> dict:
    specs: dict[str, object] = {}
    if SAP_RE.match(sap_code):
        specs["CodigoSAP"] = sap_code

    # Código corto tipo modelo/referencia 3M (ej. 1182C, 982C, 775L, 969F, 7447, 86412, 73846)
    m_model_code = re.search(r"\b(\d{3,4}[A-Z]{1,2})\b", f"{model_name} {row_name}")
    if m_model_code:
        specs["CodigoModelo"] = m_model_code.group(1)

    m_short_5 = re.search(r"(?<![\d.,])\b(\d{5})\b(?![\d.]|,\d)", row_name)
    if m_short_5:
        specs["CodigoCorto3M"] = m_short_5.group(1)

    specs["Serie"] = series

    # Grano / grado abrasivo (+ no es \w, por eso no se usa \b al final de 36+/180+)
    grains = []
    for g in re.findall(
        r"(?<!\w)(\d{2,3}\+|P\d{2,4}|A\d{1,3}|[AS]?(?:CRS|MED|FIN|VFN|AVFN|SFN|XCS|HD|XH))(?!\w)",
        row_name,
    ):
        if g not in grains:
            grains.append(g)
    if grains:
        specs["Grano"] = ", ".join(grains)

    # Dimensiones en mm / cm / m (evita falsos positivos como "5 x 50 discos/caja")
    dims = re.findall(
        r"\b(?:\d+(?:[.,]\d+)?\s*(?:mm|cm|m)\s*x\s*\d+(?:[.,]\d+)?(?:\s*(?:mm|cm|m))?(?:\s*x\s*\d+(?:[.,]\d+)?\s*(?:mm|cm|m))?|\d+(?:[.,]\d+)?\s*x\s*\d+(?:[.,]\d+)?\s*(?:mm|cm|m)|\d+(?:[.,]\d+)?\s*(?:mm|cm))\b",
        row_name,
        re.IGNORECASE,
    )
    clean_dims = []
    for d in dims:
        d_norm = re.sub(r"\s+", " ", d).strip()
        if d_norm not in clean_dims:
            clean_dims.append(d_norm)
    if clean_dims:
        specs["Dimensiones"] = "; ".join(clean_dims[:3])

    # Potencia o capacidad neumática/eléctrica
    m_pow = re.search(r"\b(\d+(?:[.,]\d+)?\s*(?:W|HP|RPM|V))\b", row_name, re.IGNORECASE)
    if m_pow:
        specs["CapacidadOperativa"] = re.sub(r"\s+", " ", m_pow.group(1)).strip()

    # Fijación / formato / norma
    tags = []
    for tag, pat in [
        ("Ranurado", r"\bRanurado\b"),
        ("Hookit™", r"\bHookit\b"),
        ("Roloc™", r"\bRoloc\b"),
        ("Multiagujeros", r"\bMultiagujero"),
        ("Autoaspirada", r"\bautoaspir"),
        ("M14", r"\bM14\b"),
        ("T41", r"\bT41\b"),
        ("T27", r"\bT27\b"),
        ("T1", r"\bT1\b"),
        ("EN", r"\bEN\b"),
    ]:
        if re.search(pat, f"{model_name} {row_name}", re.IGNORECASE):
            tags.append(tag)
    if tags:
        specs["Caracteristicas"] = ", ".join(tags)

    if minimo:
        specs["PedidoMinimo"] = minimo
    if uv:
        specs["UnidadVenta"] = uv

    if extra:
        specs.update(extra)

    specs["OrigenCatalogo"] = f"Catálogo 3M España Abrasivos Industriales 2024 (pág. {page_no})"
    return specs


def extract_fragment_spans(page: pymupdf.Page) -> list[dict]:
    """
    Convierte una página en fragmentos de línea separados cuando hay saltos horizontales > 12pt
    para evitar que PyMuPDF fusione columnas adyacentes (ej. Descripción + Mínimo + UV).
    """
    d = page.get_text("dict")
    frags = []
    for b in d.get("blocks", []):
        if b.get("type") != 0:
            continue
        for line in b.get("lines", []):
            spans = [s for s in line.get("spans", []) if norm_text(s.get("text", ""))]
            if not spans:
                continue
            spans.sort(key=lambda s: s["bbox"][0])

            groups = [[spans[0]]]
            for sp in spans[1:]:
                prev = groups[-1][-1]
                gap = sp["bbox"][0] - prev["bbox"][2]
                # Separar solo si hay salto grande de columna y no es continuación inmediata
                if gap > 14.0:
                    groups.append([sp])
                else:
                    groups[-1].append(sp)

            for grp in groups:
                txt = norm_text("".join(s["text"] for s in grp))
                if not txt:
                    continue
                x0 = min(s["bbox"][0] for s in grp)
                y0 = min(s["bbox"][1] for s in grp)
                x1 = max(s["bbox"][2] for s in grp)
                y1 = max(s["bbox"][3] for s in grp)
                max_sz = max(round(s["size"], 1) for s in grp)
                color = grp[0].get("color", 0)
                frags.append({
                    "txt": txt,
                    "x0": x0,
                    "y0": y0,
                    "x1": x1,
                    "y1": y1,
                    "yc": (y0 + y1) / 2.0,
                    "sz": max_sz,
                    "color": color,
                })
    frags.sort(key=lambda f: (round(f["y0"], 1), round(f["x0"], 1)))
    return frags


def parse_regular_pages(doc: pymupdf.Document) -> list[dict]:
    products = []
    macro_section = ""
    family = ""
    model_name = ""
    model_desc_lines: list[str] = []
    model_bullets: list[str] = []

    target_pages = list(range(23, 86)) + list(range(89, 117))

    for pno in target_pages:
        if pno in SKIP_PAGES:
            continue

        page = doc[pno - 1]
        frags = extract_fragment_spans(page)

        # Filtrar pie/número de página y cabeceras fijas superiores de plantilla
        filtered = []
        for f in frags:
            t = f["txt"]
            if f["color"] == 0xFFFFFF and re.match(r"^\d{1,3}$", t):
                continue
            if t in {"UV = Unidad de Venta", "ID del producto", "Descripción", "Mínimo", "UV"}:
                continue
            if t == "ID del producto Descripción":
                continue
            filtered.append(f)

        # Detectar posiciones x_id de SAP IDs reales en esta página
        sap_frags = [f for f in filtered if SAP_RE.match(f["txt"]) and f["sz"] <= 8.5]
        x_id = None
        if sap_frags:
            xs = sorted(f["x0"] for f in sap_frags)
            x_id = xs[len(xs) // 2]

        # Primero procesar títulos, párrafos narrativos y construir segmentos verticales por modelo/tabla
        # Un modelo puede aparecer arriba de su tabla, o una página puede tener 2-3 modelos con sus tablas.
        # Ordenar y recorrer secuencialmente para actualizar contexto de macro_section / family / model_name,
        # y agrupar bloques contiguos de tabla entre encabezados (sz >= 12) o viñetas (y de bullets).
        table_groups: list[dict] = []
        current_group: dict | None = None

        # Para unir títulos partidos en 2 líneas consecutivas (ej. pág 48, 54, 74)
        idx = 0
        merged_title_indices = set()
        while idx < len(filtered):
            if idx in merged_title_indices:
                idx += 1
                continue
            f = filtered[idx]
            sz = f["sz"]
            t = f["txt"]

            if sz >= 28.0:
                if t != macro_section:
                    macro_section = t
                idx += 1
                continue

            if 16.0 <= sz <= 20.0:
                if t != family:
                    family = t
                idx += 1
                continue

            if 12.0 <= sz <= 14.5:
                title_parts = [t]
                j = idx + 1
                while j < len(filtered):
                    nf = filtered[j]
                    if 12.0 <= nf["sz"] <= 14.5 and (nf["y0"] - f["y1"]) < 20.0 and abs(nf["x0"] - f["x0"]) < 15.0:
                        title_parts.append(nf["txt"])
                        merged_title_indices.add(j)
                        f = nf
                        j += 1
                    else:
                        break
                new_model = join_wrapped_lines(title_parts)
                if new_model != model_name:
                    model_name = new_model
                    model_desc_lines = []
                    model_bullets = []
                # Cerrar grupo de tabla anterior si hubiera
                current_group = None
                idx = j
                continue

            # ¿Es una fila de tabla o texto descriptivo?
            is_table_frag = False
            if x_id is not None and f["sz"] <= 7.8:
                # Si está en rango horizontal de tabla y no empieza con viñeta
                if not t.startswith("•") and f["x0"] >= x_id - 12.0:
                    is_table_frag = True

            if is_table_frag:
                if current_group is None:
                    current_group = {
                        "macro": macro_section,
                        "family": family,
                        "model": model_name,
                        "desc": join_wrapped_lines(model_desc_lines),
                        "bullets": list(model_bullets),
                        "frags": [],
                    }
                    table_groups.append(current_group)
                current_group["frags"].append(f)
            else:
                # Si veníamos de una tabla y aparece una viñeta o párrafo >= 7.8pt, es narrativa del modelo actual
                if f["sz"] >= 7.6 or t.startswith("•"):
                    current_group = None
                    if t.startswith("•"):
                        model_bullets.append(t.lstrip("•").strip())
                    else:
                        # Continuación de viñeta indentada o párrafo descriptivo
                        if model_bullets and f["x0"] >= (x_id + 12 if x_id else 72):
                            model_bullets[-1] = join_wrapped_lines([model_bullets[-1], t])
                        else:
                            model_desc_lines.append(t)

            idx += 1

        # Procesar cada grupo tabular encontrado en la página
        for grp in table_groups:
            g_frags = grp["frags"]
            g_saps = [f for f in g_frags if SAP_RE.match(f["txt"]) and abs(f["x0"] - x_id) <= 14.0]
            if not g_saps:
                continue
            g_saps.sort(key=lambda f: f["yc"])

            # Definir bandas verticales [y_top, y_bottom) para cada fila SAP
            bands = []
            for k, sf in enumerate(g_saps):
                y_prev = g_saps[k - 1]["yc"] if k > 0 else sf["yc"] - 24.0
                y_next = g_saps[k + 1]["yc"] if k + 1 < len(g_saps) else sf["yc"] + 30.0
                y_top = (y_prev + sf["yc"]) / 2.0 if k > 0 else sf["y0"] - 14.0
                y_bot = (sf["yc"] + y_next) / 2.0 if k + 1 < len(g_saps) else sf["y1"] + 16.0
                bands.append({
                    "sap": sf["txt"],
                    "yc": sf["yc"],
                    "y_top": y_top,
                    "y_bot": y_bot,
                    "desc_frags": [],
                    "min_vals": [],
                    "uv_vals": [],
                })

            for f in g_frags:
                if SAP_RE.match(f["txt"]) and abs(f["x0"] - x_id) <= 14.0:
                    continue
                # Buscar banda cuyo [y_top, y_bot) contiene f["yc"] (o la más cercana)
                best_band = None
                best_dist = 1e9
                for b in bands:
                    if b["y_top"] <= f["yc"] <= b["y_bot"]:
                        dist = abs(f["yc"] - b["yc"])
                        if dist < best_dist:
                            best_dist = dist
                            best_band = b
                if best_band is None:
                    # fallback dentro de tolerancia de 14pt
                    for b in bands:
                        dist = abs(f["yc"] - b["yc"])
                        if dist < 14.0 and dist < best_dist:
                            best_dist = dist
                            best_band = b
                if best_band is None:
                    continue

                rel_x = f["x0"] - x_id
                if 35.0 <= rel_x < 400.0:
                    best_band["desc_frags"].append(f)
                elif 400.0 <= rel_x < 466.0 and re.match(r"^\d+(?:[.,]\d+)?$", f["txt"]):
                    best_band["min_vals"].append(f["txt"])
                elif rel_x >= 466.0:
                    best_band["uv_vals"].append(f["txt"])

            for b in bands:
                b["desc_frags"].sort(key=lambda f: (round(f["y0"], 1), round(f["x0"], 1)))
                row_name = clean_row_name(" ".join(f["txt"] for f in b["desc_frags"]))
                minimo = b["min_vals"][0] if b["min_vals"] else ""
                uv = b["uv_vals"][0] if b["uv_vals"] else ""

                m_title = clean_title(grp["model"])
                if not row_name:
                    row_name = m_title

                # Enriquecimiento de ficha con métricas visuales de págs. 6, 16-18 para 1182C y 1187C
                extra_desc = ""
                extra_specs: dict[str, object] = {}
                if "1182C" in f"{m_title} {row_name}":
                    extra_desc = " Rendimiento verificado 3M™ Cubitron™ 3 en acero al carbono: hasta +26% velocidad de corte inicial, +36% velocidad sostenida y +34% material eliminado frente a abrasivos cerámicos convencionales (hasta +60% más material eliminado vs 982C)."
                    extra_specs["MaterialObjetivo"] = "Acero al carbono y acero templado"
                    extra_specs["VentajaRendimiento"] = "Hasta +60% material eliminado vs 982C"
                elif "1187C" in f"{m_title} {row_name}":
                    extra_desc = " Rendimiento verificado 3M™ Cubitron™ 3 en acero inoxidable: corte en frío con hasta +43% velocidad de corte inicial, +61% velocidad sostenida y +52% material eliminado."
                    extra_specs["MaterialObjetivo"] = "Acero inoxidable y metales termosensibles"
                    extra_specs["VentajaRendimiento"] = "Hasta +61% velocidad constante; corte en frío"

                base_desc = grp["desc"]
                if not base_desc:
                    base_desc = f"Producto abrasivo industrial {m_title} de alto rendimiento 3M™."
                if grp["bullets"]:
                    bullets_txt = " | ".join(grp["bullets"][:3])
                    full_desc = f"{base_desc}{extra_desc} Beneficios clave: {bullets_txt}".strip()
                else:
                    full_desc = f"{base_desc}{extra_desc}".strip()

                fam = grp["family"] or "Abrasivos Industriales"
                bline = get_business_line(grp["macro"], fam, f"{m_title} {row_name}")
                series = detect_series(m_title, row_name, fam)
                specs = extract_specs(
                    b["sap"], row_name, m_title, fam, series, minimo, uv, pno, extra_specs
                )
                app = FAMILY_APPLICATIONS.get(
                    fam,
                    "Desbaste, lijado, acondicionamiento y acabado industrial profesional en metalmecánica, carpintería técnica e industria.",
                )

                products.append({
                    "Brand": "3M",
                    "BusinessLine": bline,
                    "Family": fam,
                    "Series": series,
                    "Code": b["sap"],
                    "Name": row_name,
                    "Description": full_desc,
                    "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                    "Application": app,
                    "Status": "Disponible",
                    "_page": pno,
                    "_is_configurable": False,
                })

    return products


def parse_configurable_belt_pages(doc: pymupdf.Document) -> list[dict]:
    """
    Extrae las tablas de bandas configurables de las páginas 87 y 88.
    Se marcan con `_is_configurable=True` para que en la deduplicación prevalezcan
    las fichas con dimensiones específicas (págs. 96, 100, 101) cuando el SAP ID se repite.
    """
    products = []
    for pno in (87, 88):
        page = doc[pno - 1]
        frags = extract_fragment_spans(page)

        # Detectar encabezados de subsección en pág. 87/88
        headings = []
        for f in frags:
            if f["sz"] >= 14.0 and ("3M™" in f["txt"] or "Scotch" in f["txt"]):
                headings.append((f["y0"], norm_text(f["txt"]).replace("‑", "-")))
        headings.sort()

        def heading_for_y(y0: float) -> str:
            cur = headings[0][1] if headings else "3M™ Trizact™"
            for hy, htxt in headings:
                if hy <= y0 + 2.0:
                    cur = htxt
            return cur

        # Separar mitad izquierda (x0 < 290) y mitad derecha (x0 >= 290)
        for side_filter in (lambda x: x < 290.0, lambda x: x >= 290.0):
            side_frags = [f for f in frags if side_filter(f["x0"]) and f["sz"] <= 9.5]
            sap_anchors = [f for f in side_frags if SAP_RE.match(f["txt"])]
            for sf in sap_anchors:
                row_items = [
                    f for f in side_frags
                    if abs(f["yc"] - sf["yc"]) <= 3.0 and f["x0"] > sf["x0"] + 15.0
                ]
                row_items.sort(key=lambda f: f["x0"])
                if len(row_items) >= 2:
                    material = row_items[0]["txt"]
                    grano = row_items[1]["txt"]
                elif len(row_items) == 1:
                    material = row_items[0]["txt"]
                    grano = ""
                else:
                    material = ""
                    grano = ""

                sec = heading_for_y(sf["y0"])
                is_nw = "Scotch-Brite" in sec or "no tejida" in sec.lower()
                fam = "Bandas de material no tejido" if is_nw else "Bandas abrasivas"
                bline = (
                    "Acabado y Acondicionamiento de Superficies"
                    if is_nw
                    else "Abrasivos Industriales y Desbaste"
                )
                if "Trizact" in sec:
                    series = f"Trizact™ {material}".strip()
                elif is_nw:
                    series = f"Scotch-Brite™ {material}".strip()
                else:
                    series = f"3M™ {material}".strip()

                name = f"Banda Abrasiva Configurable {sec} {material} Grano {grano}".strip()
                name = re.sub(r"\s+", " ", name)
                desc = (
                    f"Código de producto configurable 3M™ para bandas abrasivas a medida ({sec}, material {material}, grano {grano}). "
                    "Permite solicitar ancho y largo personalizados dentro de la gama Core de bandas 3M™."
                )
                specs = {
                    "CodigoSAP": sf["txt"],
                    "CodigoModelo": material,
                    "Serie": series,
                    "Grano": grano,
                    "Formato": "Banda abrasiva configurable (ancho y largo personalizables)",
                    "Gama": sec,
                    "OrigenCatalogo": f"Catálogo 3M España Abrasivos Industriales 2024 (pág. {pno})",
                }
                products.append({
                    "Brand": "3M",
                    "BusinessLine": bline,
                    "Family": fam,
                    "Series": series,
                    "Code": sf["txt"],
                    "Name": name,
                    "Description": desc,
                    "TechnicalSpecs": json.dumps(specs, ensure_ascii=False),
                    "Application": FAMILY_APPLICATIONS[fam],
                    "Status": "Disponible",
                    "_page": pno,
                    "_is_configurable": True,
                })
    return products


def get_visual_featured_products() -> list[dict]:
    """Producto destacado exclusivamente visualmente en la página 19."""
    return [
        {
            "Brand": "3M",
            "BusinessLine": "Abrasivos Industriales y Desbaste",
            "Family": "Discos de malla (Extracción de polvo)",
            "Series": "3M Xtract™ Cubitron™ II 710W",
            "Code": "3M-710W",
            "Name": "3M Xtract™ Cubitron™ II Disco de Malla 710W Libre de Polvo",
            "Description": (
                "Disco abrasivo de malla premium con grano cerámico de forma precisa 3M Cubitron™ II y patrón de agujeros único. "
                "Ofrece hasta un 97% de extracción de polvo, velocidad de corte líder en la industria y diseño optimizado para trabajar con menor presión del operario."
            ),
            "TechnicalSpecs": json.dumps({
                "CodigoModelo": "710W",
                "Serie": "3M Xtract™ Cubitron™ II",
                "Tecnologia": "Grano cerámico PSG + malla libre de polvo",
                "ExtraccionPolvo": "Hasta 97%",
                "Caracteristicas": "Patrón único Xtract™ Multiagujeros",
                "OrigenCatalogo": "Catálogo 3M España Abrasivos Industriales 2024 (pág. 19)",
            }, ensure_ascii=False),
            "Application": FAMILY_APPLICATIONS["Discos de malla (Extracción de polvo)"],
            "Status": "Disponible",
            "_page": 19,
            "_is_configurable": False,
        }
    ]


def deduplicate_products(raw_products: list[dict]) -> tuple[list[dict], list[str]]:
    by_code: dict[str, dict] = {}
    duplicates: list[str] = []

    for item in raw_products:
        code_u = item["Code"].strip().upper()
        if code_u not in by_code:
            by_code[code_u] = item
        else:
            duplicates.append(code_u)
            existing = by_code[code_u]
            # Preferir siempre ficha completa (págs. 96/100/101) sobre tabla configurable (págs. 87-88)
            if existing.get("_is_configurable") and not item.get("_is_configurable"):
                by_code[code_u] = item

    clean_list = []
    for p in by_code.values():
        p_out = {k: v for k, v in p.items() if not k.startswith("_")}
        clean_list.append(p_out)
    return clean_list, duplicates


def main():
    doc = pymupdf.open(PDF_PATH)

    # Conteo de referencia por regex en el cuerpo del catálogo
    regex_saps = set()
    for pno in range(23, 117):
        regex_saps.update(re.findall(r"\b7[01]\d{8}\b", doc[pno - 1].get_text("text")))

    reg_items = parse_regular_pages(doc)
    cfg_items = parse_configurable_belt_pages(doc)
    vis_items = get_visual_featured_products()
    doc.close()

    all_raw = reg_items + cfg_items + vis_items
    clean_products, dups = deduplicate_products(all_raw)

    # Validaciones estrictas de calidad y ausencia de precios
    parsed_saps = {p["Code"] for p in clean_products if SAP_RE.match(p["Code"])}
    missing_saps = sorted(regex_saps - parsed_saps)
    short_names = [(p["Code"], p["Name"]) for p in clean_products if len(p["Name"]) < 12]
    price_hits = []
    for p in clean_products:
        blob = f"{p['Name']} {p['Description']} {p['TechnicalSpecs']} {p['Application']}"
        if re.search(r"€|\bEUR\b|\bUSD\b|\$", blob):
            price_hits.append(p["Code"])
        json.loads(p["TechnicalSpecs"])

    print(f"SAP IDs detectados por regex (pp. 23-116): {len(regex_saps)}")
    print(f"Registros brutos extraídos: {len(all_raw)} (regulares={len(reg_items)}, configurables={len(cfg_items)}, visuales={len(vis_items)})")
    print(f"Duplicados consolidados: {len(dups)}")
    print(f"Total productos únicos 3M: {len(clean_products)}")
    print(f"SAP IDs faltantes: {len(missing_saps)} -> {missing_saps[:10]}")
    print(f"Nombres sospechosamente cortos (<12 chars): {len(short_names)} -> {short_names[:10]}")
    print(f"Menciones de precios detectadas: {len(price_hits)} -> {price_hits[:10]}")

    assert not missing_saps, f"Faltan códigos SAP: {missing_saps[:10]}"
    assert not short_names, f"Nombres inválidos: {short_names[:10]}"
    assert not price_hits, f"Precios detectados en: {price_hits[:10]}"
    assert len(clean_products) == len(regex_saps) + len(vis_items)

    with open(OUT_JSON_PATH, "w", encoding="utf-8") as f:
        json.dump(clean_products, f, ensure_ascii=False, indent=2)

    print(f"\nArchivo generado: {OUT_JSON_PATH}")
    print("\n=== MUESTRAS POR LÍNEA DE NEGOCIO / FAMILIA ===")
    seen_fams = set()
    for p in clean_products:
        if p["Family"] not in seen_fams:
            seen_fams.add(p["Family"])
            print(f"  [{p['BusinessLine']} | {p['Family']}] {p['Code']} -> {p['Name'][:95]}")


if __name__ == "__main__":
    main()
