#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Script de extracción, traducción técnica, deduplicación y poblado del Catálogo Oficial HUBBELL
en la base de datos relacional y motores de búsqueda FTS5 de AgenteVentasPower.

Fuentes oficiales analizadas en Catalogos/hubbell (traducidas del inglés al español técnico):
1. Hubbell-Wiring-Device-Kellems-Catalog.pdf (1,020 páginas):
   - Tomas y clavijas de hoja recta HBL® Extra Heavy Duty e Insulgrip® (Sección B)
   - Conectores media vuelta Twist-Lock® y Safety-Shroud® estancos (Secciones C y D)
   - Interruptores industriales de palanca HBL® Extra Heavy Duty (Sección E)
   - Desconectadores de seguridad Circuit-Lock® NEMA 4X / IP69K (Sección G)
   - Conectores Pin & Sleeve IEC 60309 y Advantage™ Switch-Rated (Sección H)
   - Conectores unipolares Cam-Type Serie 15/16 y cajas Spider® II (Sección I)
   - Protección de falla a tierra GFCI AUTOGUARD® y AFCI (Sección M)
   - Dispositivos Grado Hospitalario UL 498 (Sección N)
   - Supresores de sobretensiones SpikeShield® Tipo 1 hasta 132 kA (Sección O)
   - Tapas intemperie Extra Duty y cajas de piso SystemOne (Secciones P y Q)
   - Mallas sujetacables y prensaestopas Kellems® (Sección Y)
2. DA.pdf (212 páginas - Hubbell Power Systems / Anderson® / Fargo®):
   - Retenciones y remates aéreos automáticos y empernados (Sección DA)
   - Empalmes aéreos automáticos y de compresión Versa-Crimp® (Sección DB)
   - Grapas de línea viva (hot-line clamps) y estribos (Sección DC)
   - Conectores de uso general y ranura paralela (Sección DD)
   - Herrajes preformados para retenidas y conductores (Sección DE)
   - Terminales de compresión bimetálicos y cobre VERSAtile™ (Sección DF)
   - Herramientas hidráulicas Versa-Crimp® y pelacables UtilityTool® (Sección DG)
   - Conectores de puesta a tierra y telecomunicaciones (Sección DH)
   - Compuestos antioxidantes Versa-Seal® y separadores de línea (Sección DI)
3. Overhead Switches - Hookstick-Operated (14B) (CA10230E).pdf (32 páginas - Chance®):
   - Seccionadores cuchilla monopolares M3, M3S y M3C (15kV–38kV, 600A/900A)
   - Seccionadores de tensión en línea ALTD (600A/900A, 200kV BIL)
   - Seccionadores bypass para reconectadores BP3 y BPF con portafusible Tipo C
   - Seccionadores bypass secuenciales para reguladores de tensión BPRD y BPRS

Manejo estricto de duplicados e integridad de base de datos:
- Capa 1 (en memoria): Normalización de código en mayúsculas y consolidación de referencias
  repetidas en secciones cruzadas del catálogo (ej. GC5000 en DD/DH, HBL2311SW en C/D,
  HBLS4100 en H/L, GFSG8300W en M/N).
- Capa 2 (en SQLite): Verificación de colisiones contra otras marcas antes de insertar,
  UPSERT preservando SearchCount / LastQueriedAt / CreatedAt, y reconstrucción obligatoria
  de ambos índices FTS5 (`Products_FTS` y `ProductsCatalog_fts`).
"""

import json
import os
import sqlite3

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
DB_PATHS = [
    os.path.join(BASE_DIR, "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Debug", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "AgentePower", "bin", "Release", "net8.0", "agente_ventas.db"),
    os.path.join(BASE_DIR, "publish", "agente_ventas.db"),
]


def _specs(data: dict) -> str:
    return json.dumps(data, ensure_ascii=False)


def get_hubbell_raw_catalog():
    """
    Retorna el catálogo técnico traducido y curado de Hubbell antes de la
    deduplicación en memoria. Incluye intencionalmente entradas de secciones
    cruzadas (como DD/DH o C/D) para validar el motor de consolidación.
    """
    products = []

    # =========================================================================
    # A. TOMAS Y CONECTORES INDUSTRIALES (Hubbell-Wiring-Device-Kellems)
    # =========================================================================

    # A.1 Straight Blade (HBL Extra Heavy Duty & Insulgrip) - Sección B
    straight_blade = [
        ("HBL5262", "Tomacorriente Dúplex Grado Industrial HBL5262 15A 125V NEMA 5-15R Hubbell",
         "HBL® Extra Heavy Duty", "Tomacorriente dúplex de especificación extra pesada con contactos de latón de una pieza, montaje posterior y lateral para cableado industrial.",
         {"ConfiguracionNEMA": "5-15R (2P/3H con tierra)", "Corriente": "15 A", "Tension": "125 V AC", "Grado": "Extra Heavy Duty Industrial", "Material": "Termoplástico nylon de alto impacto", "Normas": "UL 498, CSA, Fed Spec WC596"},
         "Alimentación industrial general, tableros de taller, bancos de pruebas y áreas de manufactura."),
        ("HBL5261", "Tomacorriente Simple Grado Industrial HBL5261 15A 125V NEMA 5-15R Hubbell",
         "HBL® Extra Heavy Duty", "Receptáculo sencillo de alta retención mecánica de clavija, diseñado para circuitos dedicados de 15A en 125V.",
         {"ConfiguracionNEMA": "5-15R (2P/3H con tierra)", "Corriente": "15 A", "Tension": "125 V AC", "Tipo": "Sencillo empotrable", "Normas": "UL 498, Fed Spec WC596"},
         "Circuitos dedicados para equipos de laboratorio, bombas pequeñas y estaciones de trabajo."),
        ("HBL5362", "Tomacorriente Dúplex Grado Industrial HBL5362 20A 125V NEMA 5-20R Hubbell",
         "HBL® Extra Heavy Duty", "Tomacorriente dúplex de uso extra pesado para 20A a 125V con puente de tierra automático de latón niquelado y terminales de sujeción trasera.",
         {"ConfiguracionNEMA": "5-20R (2P/3H con tierra)", "Corriente": "20 A", "Tension": "125 V AC", "Grado": "Extra Heavy Duty Industrial", "Normas": "UL 498, CSA, Fed Spec WC596"},
         "Líneas de producción, herramientas eléctricas industriales y edificios comerciales de alto tráfico."),
        ("HBL5362I", "Tomacorriente Dúplex Grado Industrial HBL5362I 20A 125V Marfil Hubbell",
         "HBL® Extra Heavy Duty", "Tomacorriente dúplex industrial de 20A color marfil con cuerpo de nylon reforzado y alta fuerza de retención de cuchillas.",
         {"ConfiguracionNEMA": "5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "Color": "Marfil", "Normas": "UL 498"},
         "Instalaciones comerciales, laboratorios, oficinas técnicas y tableros auxiliares."),
        ("HBL5362IWR", "Tomacorriente Dúplex Resistente a Intemperie HBL5362IWR 20A 125V NEMA 5-20R Hubbell",
         "HBL® Extra Heavy Duty", "Tomacorriente dúplex resistente a la intemperie (Weather-Resistant WR) con protección UV y componentes internos resistentes a la corrosión.",
         {"ConfiguracionNEMA": "5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "Caracteristica": "Weather-Resistant (WR) UV", "Color": "Marfil", "Normas": "UL 498, NEC 406.9"},
         "Tomas exteriores con tapa protectora, terrazas técnicas, cuartos de bombas y áreas húmedas."),
        ("HBL5462", "Tomacorriente Dúplex Grado Industrial HBL5462 20A 250V NEMA 6-20R Hubbell",
         "HBL® Extra Heavy Duty", "Tomacorriente dúplex de uso extra pesado para circuitos bifásicos de 250V AC y 20A con cuerpo de nylon resistente al impacto.",
         {"ConfiguracionNEMA": "6-20R (2P/3H con tierra)", "Corriente": "20 A", "Tension": "250 V AC", "Grado": "Extra Heavy Duty Industrial", "Normas": "UL 498"},
         "Equipos de aire acondicionado, compresores monofásicos/bifásicos 220-250V y maquinaria ligera."),
        ("HBL5662", "Tomacorriente Dúplex Grado Industrial HBL5662 15A 250V NEMA 6-15R Hubbell",
         "HBL® Extra Heavy Duty", "Tomacorriente dúplex industrial para 15A a 250V con contactos de latón de alta conductividad.",
         {"ConfiguracionNEMA": "6-15R (2P/3H)", "Corriente": "15 A", "Tension": "250 V AC", "Normas": "UL 498"},
         "Equipos de climatización, maquinaria de oficina de 240V e instrumentación industrial."),
        ("HBL5266C", "Clavija Recta Industrial Insulgrip® HBL5266C 15A 125V NEMA 5-15P Hubbell",
         "Insulgrip® Straight Blade", "Clavija macho aérea de nylon negro y blanco con prensaestopa Insulgrip de doble tornillo que sujeta los conductores y cubierta integral antipolvo.",
         {"ConfiguracionNEMA": "5-15P (2P/3H)", "Corriente": "15 A", "Tension": "125 V AC", "RangoCable": "0.230\" a 0.720\" (5.8 a 18.3 mm)", "Proteccion": "IP20 con sello antipolvo", "Normas": "UL 498, CSA"},
         "Extensiones industriales, herramientas portátiles y equipos móviles de planta."),
        ("HBL5366C", "Clavija Recta Industrial Insulgrip® HBL5366C 20A 125V NEMA 5-20P Hubbell",
         "Insulgrip® Straight Blade", "Clavija macho aérea de 20A 125V fabricada en nylon de alta resistencia a solventes e hidrocarburos.",
         {"ConfiguracionNEMA": "5-20P (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "RangoCable": "0.230\" a 0.720\" (5.8 a 18.3 mm)", "Normas": "UL 498"},
         "Maquinaria portátil industrial de 20A y extensiones de servicio pesado."),
        ("HBL5269C", "Conector Aéreo Hembra Insulgrip® HBL5269C 15A 125V NEMA 5-15R Hubbell",
         "Insulgrip® Straight Blade", "Conector volante hembra industrial de 15A con cámara de cableado aislada y abrazadera de alta retención mecánica.",
         {"ConfiguracionNEMA": "5-15R (2P/3H)", "Corriente": "15 A", "Tension": "125 V AC", "RangoCable": "5.8 a 18.3 mm", "Material": "Nylon negro/blanco", "Normas": "UL 498"},
         "Extensión de alimentación eléctrica segura en talleres, construcción y mantenimiento."),
        ("HBL5369C", "Conector Aéreo Hembra Insulgrip® HBL5369C 20A 125V NEMA 5-20R Hubbell",
         "Insulgrip® Straight Blade", "Cuerpo conector aéreo hembra de 20A 125V con cámaras individuales para conductores y escudo integral contra polvo.",
         {"ConfiguracionNEMA": "5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "RangoCable": "5.8 a 18.3 mm", "Normas": "UL 498"},
         "Extensiones de servicio pesado para herramientas y tableros móviles."),
        ("HBL52CM69C", "Conector Aéreo Resistente a Corrosión Insulgrip® HBL52CM69C 15A 125V Amarillo Hubbell",
         "Insulgrip® Corrosion Resistant", "Conector volante hembra amarillo de alta visibilidad fabricado en nylon resistente a corrosión y herrajes niquelados.",
         {"ConfiguracionNEMA": "5-15R (2P/3H)", "Corriente": "15 A", "Tension": "125 V AC", "Color": "Amarillo alta visibilidad", "Caracteristica": "Resistente a corrosión (Marine/Industrial)"},
         "Ambientes húmedos, plantas de procesamiento de alimentos, puertos y zonas costeras."),
        ("HBL53CM69C", "Conector Aéreo Resistente a Corrosión Insulgrip® HBL53CM69C 20A 125V Amarillo Hubbell",
         "Insulgrip® Corrosion Resistant", "Conector volante hembra de 20A resistente a ambientes corrosivos y salinos.",
         {"ConfiguracionNEMA": "5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "Color": "Amarillo alta visibilidad", "Caracteristica": "Resistente a corrosión"},
         "Industria pesquera, camaroneras, astilleros y plantas químicas."),
        ("HBL9308", "Tomacorriente Industrial de Potencia HBL9308 30A 250V NEMA 6-30R Hubbell",
         "HBL® Power Devices", "Tomacorriente de montaje en panel o caja para 30A a 250V con bornes de alta presión.",
         {"ConfiguracionNEMA": "6-30R (2P/3H con tierra)", "Corriente": "30 A", "Tension": "250 V AC", "Normas": "UL 498"},
         "Soldadoras industriales, hornos eléctricos comerciales y compresores de aire."),
        ("HBL9361", "Tomacorriente Industrial de Potencia HBL9361 50A 125V NEMA 5-50R Hubbell",
         "HBL® Power Devices", "Tomacorriente de servicio pesado para 50A 125V con cuerpo termoestable de alta estabilidad térmica.",
         {"ConfiguracionNEMA": "5-50R (2P/3H)", "Corriente": "50 A", "Tension": "125 V AC", "Normas": "UL 498"},
         "Alimentación de equipos de potencia en planta, cargadores industriales y talleres."),
        ("HBL7962", "Tomacorriente Industrial de Potencia HBL7962 50A 250V NEMA 6-50R Hubbell",
         "HBL® Power Devices", "Tomacorriente de embutir o superficie para 50A a 250V ampliamente usado en soldadoras y maquinaria pesada.",
         {"ConfiguracionNEMA": "6-50R (2P/3H con tierra)", "Corriente": "50 A", "Tension": "250 V AC", "Normas": "UL 498"},
         "Equipos de soldadura MIG/TIG, cargadores de montacargas, cortadoras de plasma y hornos.")
    ]
    for code, name, series, desc, specs, app in straight_blade:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Tomas y Conectores Industriales",
            "Family": "Tomacorrientes y Clavijas Rectas (Straight Blade)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # A.2 Twist-Lock & Watertight Safety-Shroud (20A, 30A, 50A) - Secciones C y D
    twist_lock = [
        # 20A Twist-Lock
        ("HBL2310", "Tomacorriente Media Vuelta Twist-Lock® HBL2310 20A 125V NEMA L5-20R Hubbell",
         "Twist-Lock® Insulgrip®", "Tomacorriente sencillo con bloqueo por giro (media vuelta) de 20A 125V, evita desconexiones accidentales por vibración.",
         {"ConfiguracionNEMA": "L5-20R (2P/3H con tierra)", "Corriente": "20 A", "Tension": "125 V AC", "PotenciaMotor": "1 HP", "GradoProteccion": "IP20"},
         "Servidores, racks de telecomunicaciones, maquinaria vibrante y equipos críticos."),
        ("HBL2311", "Clavija Media Vuelta Twist-Lock® HBL2311 20A 125V NEMA L5-20P Hubbell",
         "Twist-Lock® Insulgrip®", "Clavija macho de bloqueo por giro Insulgrip para 20A 125V con sujeción de cable de doble tornillo.",
         {"ConfiguracionNEMA": "L5-20P (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "PotenciaMotor": "1 HP", "RangoCable": "0.360\" a 0.930\" (9 a 24 mm)"},
         "Cables de alimentación para UPS, PDU de rack y herramientas industriales."),
        ("HBL2313", "Conector Aéreo Media Vuelta Twist-Lock® HBL2313 20A 125V NEMA L5-20R Hubbell",
         "Twist-Lock® Insulgrip®", "Conector volante hembra con seguro por giro de 20A 125V en cuerpo de nylon resistente a impactos y químicos.",
         {"ConfiguracionNEMA": "L5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "RangoCable": "9 a 24 mm"},
         "Extensiones eléctricas industriales anti-desconexión."),
        ("HBL2320", "Tomacorriente Media Vuelta Twist-Lock® HBL2320 20A 250V NEMA L6-20R Hubbell",
         "Twist-Lock® Insulgrip®", "Tomacorriente sencillo Twist-Lock de 20A 250V con cara de nylon de alta resistencia térmica.",
         {"ConfiguracionNEMA": "L6-20R (2P/3H)", "Corriente": "20 A", "Tension": "250 V AC", "PotenciaMotor": "2 HP"},
         "PDUs de centros de datos, maquinaria bifásica 220-240V y equipos de laboratorio."),
        ("HBL2321", "Clavija Media Vuelta Twist-Lock® HBL2321 20A 250V NEMA L6-20P Hubbell",
         "Twist-Lock® Insulgrip®", "Clavija macho aérea con bloqueo mecánico por giro para 20A a 250V AC.",
         {"ConfiguracionNEMA": "L6-20P (2P/3H)", "Corriente": "20 A", "Tension": "250 V AC", "PotenciaMotor": "2 HP", "RangoCable": "9 a 24 mm"},
         "Conexión de UPS, servidores y equipos de proceso en 220/240V."),
        ("HBL2323", "Conector Aéreo Media Vuelta Twist-Lock® HBL2323 20A 250V NEMA L6-20R Hubbell",
         "Twist-Lock® Insulgrip®", "Conector volante hembra Twist-Lock de 20A 250V con terminación por tornillo posterior.",
         {"ConfiguracionNEMA": "L6-20R (2P/3H)", "Corriente": "20 A", "Tension": "250 V AC", "PotenciaMotor": "2 HP"},
         "Acometidas flexibles de maquinaria y extensiones de 240V."),
        ("HBL2311SW", "Clavija Hermética Watertight Safety-Shroud® HBL2311SW 20A 125V NEMA L5-20P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Clavija Twist-Lock hermética con carcasa Valox® resistente a lavado a presión, polvo e impactos. Bloqueo seguro y sellado UL Type 4X.",
         {"ConfiguracionNEMA": "L5-20P (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "GradoProteccion": "IP66 / UL Type 4X, 12", "Material": "Valox® termoplástico"},
         "Plantas de alimentos y bebidas, lavado industrial, exteriores y agricultura."),
        ("HBL2313SW", "Conector Aéreo Hermético Watertight Safety-Shroud® HBL2313SW 20A 125V NEMA L5-20R IP66 Hubbell",
         "Watertight Safety-Shroud®", "Conector volante hermético de 20A 125V con collarín de sellado contra humedad y polvo IP66 / NEMA 4X.",
         {"ConfiguracionNEMA": "L5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "GradoProteccion": "IP66 / UL Type 4X, 12"},
         "Conexiones aéreas expuestas a humedad, chorros de agua y polvo industrial."),
        ("HBL2310SW", "Tomacorriente Hermético Watertight Safety-Shroud® HBL2310SW 20A 125V NEMA L5-20R IP66 Hubbell",
         "Watertight Safety-Shroud®", "Receptáculo de tablero con tapa abatible sellada de goma para 20A 125V, apto para lavado industrial.",
         {"ConfiguracionNEMA": "L5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "GradoProteccion": "IP66 / UL Type 4X, 12"},
         "Tableros de control y máquinas en plantas procesadoras de alimentos y bebidas."),
        ("HBL2321SW", "Clavija Hermética Watertight Safety-Shroud® HBL2321SW 20A 250V NEMA L6-20P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Clavija hermética de bloqueo por giro para 20A 250V con protección UL Type 4X e IP66.",
         {"ConfiguracionNEMA": "L6-20P (2P/3H)", "Corriente": "20 A", "Tension": "250 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Equipos portátiles de 220-240V en ambientes húmedos o con lavado frecuente."),
        ("HBL2323SW", "Conector Aéreo Hermético Watertight Safety-Shroud® HBL2323SW 20A 250V NEMA L6-20R IP66 Hubbell",
         "Watertight Safety-Shroud®", "Conector volante hermético IP66 para 20A 250V en cuerpo Valox® de alta durabilidad.",
         {"ConfiguracionNEMA": "L6-20R (2P/3H)", "Corriente": "20 A", "Tension": "250 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Extensiones herméticas para bombas sumergibles, mezcladoras y equipos móviles."),
        ("HBL2320SW", "Tomacorriente Hermético Watertight Safety-Shroud® HBL2320SW 20A 250V NEMA L6-20R IP66 Hubbell",
         "Watertight Safety-Shroud®", "Receptáculo con brida hermética para montaje en tablero o caja FD de 20A 250V.",
         {"ConfiguracionNEMA": "L6-20R (2P/3H)", "Corriente": "20 A", "Tension": "250 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Puntos de conexión en planta industrial sometida a salpicaduras o lavado."),
        ("HBL2411SW", "Clavija Hermética Watertight Safety-Shroud® HBL2411SW 20A 125/250V NEMA L14-20P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Clavija Twist-Lock hermética de 3 polos 4 hilos con tierra para sistemas bifásicos con neutro 125/250V.",
         {"ConfiguracionNEMA": "L14-20P (3P/4H con tierra)", "Corriente": "20 A", "Tension": "125/250 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Generadores portátiles, torres de iluminación y tableros temporales en intemperie."),
        ("HBL2515", "Base Macho Empotrable Flanged Inlet Twist-Lock® HBL2515 20A 3F 120/208V NEMA L21-20P Hubbell",
         "Twist-Lock® Insulgrip®", "Toma macho empotrable con brida (Flanged Inlet) de 4 polos 5 hilos para sistemas trifásicos 120/208V.",
         {"ConfiguracionNEMA": "L21-20P (4P/5H)", "Corriente": "20 A", "Tension": "3F 120/208 V AC", "GradoProteccion": "IP20"},
         "Entradas de energía a tableros móviles, racks y equipos audiovisuales trifásicos."),
        ("HBL2515SW", "Base Macho Hermética Watertight Safety-Shroud® HBL2515SW 20A 3F 120/208V NEMA L21-20P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Base macho empotrable con brida hermética Valox® IP66 para entrada de energía trifásica 20A.",
         {"ConfiguracionNEMA": "L21-20P (4P/5H)", "Corriente": "20 A", "Tension": "3F 120/208 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Entradas de alimentación a gabinetes móviles, unidades refrigeradas y eventos al aire libre."),

        # 30A Twist-Lock
        ("HBL2610", "Tomacorriente Media Vuelta Twist-Lock® HBL2610 30A 125V NEMA L5-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Tomacorriente sencillo Twist-Lock para 30A a 125V con terminales traseros y laterales reforzados.",
         {"ConfiguracionNEMA": "L5-30R (2P/3H)", "Corriente": "30 A", "Tension": "125 V AC", "PotenciaMotor": "2 HP"},
         "UPS de 3 kVA, PDUs de alta capacidad, generadores y equipos comerciales."),
        ("HBL2611", "Clavija Media Vuelta Twist-Lock® HBL2611 30A 125V NEMA L5-30P Hubbell",
         "Twist-Lock® Insulgrip®", "Clavija macho Twist-Lock Insulgrip de 30A 125V con excelente retención mecánica del cable.",
         {"ConfiguracionNEMA": "L5-30P (2P/3H)", "Corriente": "30 A", "Tension": "125 V AC", "PotenciaMotor": "2 HP"},
         "Acometidas de UPS, embarcaciones y tableros portátiles."),
        ("HBL2613", "Conector Aéreo Media Vuelta Twist-Lock® HBL2613 30A 125V NEMA L5-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Conector volante hembra Twist-Lock de 30A 125V fabricado en nylon industrial.",
         {"ConfiguracionNEMA": "L5-30R (2P/3H)", "Corriente": "30 A", "Tension": "125 V AC"},
         "Extensiones industriales y cables de servicio de 30A."),
        ("HBL2611SW", "Clavija Hermética Watertight Safety-Shroud® HBL2611SW 30A 125V NEMA L5-30P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Clavija hermética de 30A 125V con envolvente Valox® para operación en ambientes húmedos y de lavado.",
         {"ConfiguracionNEMA": "L5-30P (2P/3H)", "Corriente": "30 A", "Tension": "125 V AC", "GradoProteccion": "IP66 / UL Type 4X, 12"},
         "Entornos marinos, lavadoras industriales y generadores a la intemperie."),
        ("HBL2620", "Tomacorriente Media Vuelta Twist-Lock® HBL2620 30A 250V NEMA L6-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Tomacorriente sencillo de bloqueo por giro de 30A a 250V AC, estándar para data centers y maquinaria 220V.",
         {"ConfiguracionNEMA": "L6-30R (2P/3H)", "Corriente": "30 A", "Tension": "250 V AC", "PotenciaMotor": "2 HP"},
         "Racks de servidores (PDU 30A), UPS de 5-6 kVA y equipos industriales de 220V."),
        ("HBL2621", "Clavija Media Vuelta Twist-Lock® HBL2621 30A 250V NEMA L6-30P Hubbell",
         "Twist-Lock® Insulgrip®", "Clavija macho aérea Twist-Lock de 30A 250V con prensaestopa de nylon de alto torque.",
         {"ConfiguracionNEMA": "L6-30P (2P/3H)", "Corriente": "30 A", "Tension": "250 V AC", "PotenciaMotor": "2 HP", "RangoCable": "0.350\" a 1.150\" (9 a 29 mm)"},
         "Cables de alimentación de PDUs, UPS y maquinaria de 240V."),
        ("HBL2621S", "Clavija con Collarín Protector Safety-Shroud® HBL2621S 30A 250V NEMA L6-30P Hubbell",
         "Safety-Shroud® Twist-Lock®", "Clavija Twist-Lock con faldón protector Valox que impide doblar las cuchillas o tocar contactos durante la inserción.",
         {"ConfiguracionNEMA": "L6-30P (2P/3H)", "Corriente": "30 A", "Tension": "250 V AC", "GradoProteccion": "IP20"},
         "Conexiones frecuentes en centros de datos, plantas industriales y laboratorios."),
        ("HBL2623", "Conector Aéreo Media Vuelta Twist-Lock® HBL2623 30A 250V NEMA L6-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Conector volante hembra de 30A 250V con cámara antipolvo integrada.",
         {"ConfiguracionNEMA": "L6-30R (2P/3H)", "Corriente": "30 A", "Tension": "250 V AC"},
         "Extensiones de potencia de 220/240V hasta 30A."),
        ("HBL2710", "Tomacorriente Media Vuelta Twist-Lock® HBL2710 30A 125/250V NEMA L14-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Tomacorriente de 3 polos 4 hilos con tierra para 30A 125/250V AC (estándar para transferencia de generadores).",
         {"ConfiguracionNEMA": "L14-30R (3P/4H con tierra)", "Corriente": "30 A", "Tension": "125/250 V AC", "PotenciaMotor": "2 HP"},
         "Tableros de transferencia de generadores, cajas Spider y sistemas bifásicos con neutro."),
        ("HBL2711", "Clavija Media Vuelta Twist-Lock® HBL2711 30A 125/250V NEMA L14-30P Hubbell",
         "Twist-Lock® Insulgrip®", "Clavija macho aérea de 30A 125/250V 4 hilos con bloqueo por giro.",
         {"ConfiguracionNEMA": "L14-30P (3P/4H)", "Corriente": "30 A", "Tension": "125/250 V AC", "PotenciaMotor": "2 HP"},
         "Acometidas de generadores portátiles de 7.5 kW y tableros temporales."),
        ("HBL2713", "Conector Aéreo Media Vuelta Twist-Lock® HBL2713 30A 125/250V NEMA L14-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Conector volante hembra de 30A 125/250V de 4 hilos con cuerpo Insulgrip.",
         {"ConfiguracionNEMA": "L14-30R (3P/4H)", "Corriente": "30 A", "Tension": "125/250 V AC"},
         "Extensiones de alimentadores temporales 120/240V."),
        ("HBL2710SW", "Tomacorriente Hermético Watertight Safety-Shroud® HBL2710SW 30A 125/250V NEMA L14-30R IP66 Hubbell",
         "Watertight Safety-Shroud®", "Tomacorriente hermético IP66 con brida y tapa sellada para 30A 125/250V.",
         {"ConfiguracionNEMA": "L14-30R (3P/4H)", "Corriente": "30 A", "Tension": "125/250 V AC", "GradoProteccion": "IP66 / UL Type 4X, 12"},
         "Plantas eléctricas de respaldo en exteriores y tableros en zonas húmedas."),
        ("HBL2711SW", "Clavija Hermética Watertight Safety-Shroud® HBL2711SW 30A 125/250V NEMA L14-30P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Clavija hermética IP66 de 30A 125/250V en cuerpo Valox negro/blanco.",
         {"ConfiguracionNEMA": "L14-30P (3P/4H)", "Corriente": "30 A", "Tension": "125/250 V AC", "GradoProteccion": "IP66 / UL Type 4X, 12"},
         "Generadores de obra y conexiones exteriores resistentes a la intemperie."),
        ("HBL2720", "Tomacorriente Media Vuelta Twist-Lock® HBL2720 30A 3F 250V NEMA L15-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Tomacorriente trifásico 3 polos 4 hilos con tierra para 30A 250V AC.",
         {"ConfiguracionNEMA": "L15-30R (3P/4H con tierra)", "Corriente": "30 A", "Tension": "3F 250 V AC", "PotenciaMotor": "3 HP"},
         "Motores trifásicos de 220V, compresores y máquinas herramienta."),
        ("HBL2721", "Clavija Media Vuelta Twist-Lock® HBL2721 30A 3F 250V NEMA L15-30P Hubbell",
         "Twist-Lock® Insulgrip®", "Clavija macho trifásica 30A 250V con bloqueo por giro.",
         {"ConfiguracionNEMA": "L15-30P (3P/4H)", "Corriente": "30 A", "Tension": "3F 250 V AC", "PotenciaMotor": "3 HP"},
         "Alimentación portátil de maquinaria trifásica a 220-240V."),
        ("HBL2723", "Conector Aéreo Media Vuelta Twist-Lock® HBL2723 30A 3F 250V NEMA L15-30R Hubbell",
         "Twist-Lock® Insulgrip®", "Conector volante hembra trifásico 30A 250V.",
         {"ConfiguracionNEMA": "L15-30R (3P/4H)", "Corriente": "30 A", "Tension": "3F 250 V AC"},
         "Extensiones trifásicas de potencia media en planta."),
        ("HBL2720SW", "Tomacorriente Hermético Watertight Safety-Shroud® HBL2720SW 30A 3F 250V NEMA L15-30R IP66 Hubbell",
         "Watertight Safety-Shroud®", "Receptáculo trifásico hermético IP66 para 30A 250V con carcasa Valox.",
         {"ConfiguracionNEMA": "L15-30R (3P/4H)", "Corriente": "30 A", "Tension": "3F 250 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Equipos trifásicos en áreas de lavado e intemperie."),
        ("HBL2721SW", "Clavija Hermética Watertight Safety-Shroud® HBL2721SW 30A 3F 250V NEMA L15-30P IP66 Hubbell",
         "Watertight Safety-Shroud®", "Clavija trifásica hermética IP66 para 30A 250V.",
         {"ConfiguracionNEMA": "L15-30P (3P/4H)", "Corriente": "30 A", "Tension": "3F 250 V AC", "GradoProteccion": "IP66 / UL Type 4X"},
         "Acometidas trifásicas móviles en ambientes exigentes."),
        ("IG2710", "Tomacorriente Tierra Aislada Twist-Lock® IG2710 30A 125/250V NEMA L14-30R Naranja Hubbell",
         "Twist-Lock® Tierra Aislada", "Tomacorriente Twist-Lock de Tierra Aislada (Isolated Ground) color naranja de alta visibilidad para evitar ruido eléctrico en tierra.",
         {"ConfiguracionNEMA": "L14-30R (3P/4H Tierra Aislada)", "Corriente": "30 A", "Tension": "125/250 V AC", "Color": "Naranja (Tierra Aislada IG)"},
         "Centros de datos, equipos médicos, estudio de grabación y electrónica sensible."),
        ("IG2720", "Tomacorriente Tierra Aislada Twist-Lock® IG2720 30A 3F 250V NEMA L15-30R Naranja Hubbell",
         "Twist-Lock® Tierra Aislada", "Tomacorriente trifásico 30A 250V con terminal de tierra aislado del chasis metálico.",
         {"ConfiguracionNEMA": "L15-30R (3P/4H Tierra Aislada)", "Corriente": "30 A", "Tension": "3F 250 V AC", "Color": "Naranja (IG)"},
         "Equipos CNC, instrumentos de precisión y cargas trifásicas sensibles."),

        # 50A Twist-Lock California Standard (CS)
        ("CS6365C", "Clavija Media Vuelta 50A California Standard CS6365C 125/250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Clavija macho de 50A con cubierta de nylon y núcleo de poliéster termoplástico para servicios pesados de potencia temporal.",
         {"Configuracion": "California Standard CS6365 (3P/4H con tierra)", "Corriente": "50 A", "Tension": "125/250 V AC", "RangoCable": "0.830\" a 1.250\" (21.1 a 31.8 mm)"},
         "Cajas Spider® II, generadores móviles de 12-15 kW, construcción y eventos."),
        ("CS6364C", "Conector Aéreo Media Vuelta 50A California Standard CS6364C 125/250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Conector volante hembra de 50A 125/250V con abrazadera externa de alta sujeción.",
         {"Configuracion": "CS6364 (3P/4H con tierra)", "Corriente": "50 A", "Tension": "125/250 V AC", "RangoCable": "21.1 a 31.8 mm"},
         "Extensiones de potencia de 50A en obra, ferias y respaldo temporal."),
        ("CS6369", "Tomacorriente Empotrable 50A California Standard CS6369 125/250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Receptáculo de panel de 50A 125/250V con carcasa metálica galvanizada e interior termoestable.",
         {"Configuracion": "CS6369 (3P/4H)", "Corriente": "50 A", "Tension": "125/250 V AC"},
         "Salidas de potencia en tableros de distribución temporal y generadores."),
        ("CS6375", "Base Macho Empotrable 50A California Standard CS6375 125/250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Toma macho empotrable (Flanged Inlet) de acero zincado con interior termoestable para 50A 125/250V.",
         {"Configuracion": "CS6375 (3P/4H)", "Corriente": "50 A", "Tension": "125/250 V AC"},
         "Entrada de alimentación principal en tableros móviles y cajas de distribución temporal."),
        ("CS8365C", "Clavija Media Vuelta 50A CS8365C 3F 250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Clavija macho de 50A para circuitos trifásicos a 250V AC.",
         {"Configuracion": "CS8365 (3P/4H con tierra)", "Corriente": "50 A", "Tension": "3F 250 V AC", "RangoCable": "21.1 a 31.8 mm"},
         "Alimentación trifásica de 50A para maquinaria pesada y equipos portátiles."),
        ("CS8364C", "Conector Aéreo Media Vuelta 50A CS8364C 3F 250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Conector volante hembra trifásico de 50A 250V.",
         {"Configuracion": "CS8364 (3P/4H)", "Corriente": "50 A", "Tension": "3F 250 V AC"},
         "Extensiones trifásicas de 50A 250V."),
        ("CS8369", "Tomacorriente Empotrable 50A CS8369 3F 250V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Receptáculo de montaje en tablero para 50A trifásico a 250V AC.",
         {"Configuracion": "CS8369 (3P/4H)", "Corriente": "50 A", "Tension": "3F 250 V AC"},
         "Tableros de distribución industrial y tomas para maquinaria de 220V trifásico."),
        ("CS8165C", "Clavija Media Vuelta 50A CS8165C 3F 480V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Clavija macho de 50A para redes trifásicas industriales a 480V AC.",
         {"Configuracion": "CS8165 (3P/4H con tierra)", "Corriente": "50 A", "Tension": "3F 480 V AC"},
         "Equipos industriales de 440-480V en minería, petróleo y manufactura."),
        ("CS8164C", "Conector Aéreo Media Vuelta 50A CS8164C 3F 480V 3P/4H Hubbell",
         "Twist-Lock® 50A", "Conector volante hembra de 50A para sistemas trifásicos a 480V AC.",
         {"Configuracion": "CS8164 (3P/4H)", "Corriente": "50 A", "Tension": "3F 480 V AC"},
         "Extensiones de potencia de 480V para soldadoras, bombas y compresores.")
    ]
    for code, name, series, desc, specs, app in twist_lock:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Tomas y Conectores Industriales",
            "Family": "Tomacorrientes y Clavijas Media Vuelta (Twist-Lock)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # A.3 Pin & Sleeve IEC 60309 & Advantage Switch-Rated - Sección H
    pin_sleeve = [
        ("HBL316R4W", "Toma Empotrable Pin & Sleeve IEC 60309 HBL316R4W 16A 2P/3H 100-130V Amarillo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente industrial hermético IEC 60309-1/2 de 16A 100-130V con codificación de color amarilla (posición horaria 4h).",
         {"NormaIEC": "IEC 60309-1 / IEC 60309-2", "Corriente": "16 A", "PolosHilos": "2P / 3H", "Tension": "100-130 V AC (4h)", "ColorCodigo": "Amarillo", "GradoProteccion": "IP67 / IP69K Hermético"},
         "Conexiones industriales monofásicas seguras en ambientes con agua y polvo."),
        ("HBL316P4W", "Clavija Aérea Pin & Sleeve IEC 60309 HBL316P4W 16A 2P/3H 100-130V Amarillo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho hermética IEC 60309 de 16A 100-130V con pines sólidos de latón y prensacable externo de alta retención.",
         {"NormaIEC": "IEC 60309", "Corriente": "16 A", "PolosHilos": "2P / 3H", "Tension": "100-130 V AC (4h)", "ColorCodigo": "Amarillo", "GradoProteccion": "IP67 / IP69K"},
         "Equipos portátiles de 110-120V en plantas industriales y construcción."),
        ("HBL320R4W", "Toma Empotrable Pin & Sleeve HBL320R4W 20A 2P/3H 125V Amarillo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente IEC Pin & Sleeve hermético de 20A 125V con contactos auto-limpiantes y tapa abatible con resorte.",
         {"Corriente": "20 A", "PolosHilos": "2P / 3H", "Tension": "125 V AC (4h)", "ColorCodigo": "Amarillo", "GradoProteccion": "IP67 / UL Type 4X"},
         "Instalaciones industriales de lavado intensivo y exteriores."),
        ("HBL320P4W", "Clavija Aérea Pin & Sleeve HBL320P4W 20A 2P/3H 125V Amarillo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho hermética de 20A 125V con faldón protector contra impacto en los pines.",
         {"Corriente": "20 A", "PolosHilos": "2P / 3H", "Tension": "125 V AC (4h)", "ColorCodigo": "Amarillo", "GradoProteccion": "IP67"},
         "Alimentación segura de equipos móviles en plantas fabriles."),
        ("HBL320C4W", "Conector Aéreo Hembra Pin & Sleeve HBL320C4W 20A 2P/3H 125V Amarillo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Conector volante hembra hermético de 20A 125V con cuerpo monolítico resistente a químicos.",
         {"Corriente": "20 A", "PolosHilos": "2P / 3H", "Tension": "125 V AC (4h)", "GradoProteccion": "IP67 / IP69K"},
         "Extensiones industriales herméticas de 125V."),
        ("C320R6WA", "Toma Empotrable Pin & Sleeve Hubbell-PRO C320R6WA 16/20A 2P/3H 220-250V Azul IP67",
         "Hubbell-PRO IEC 60309", "Tomacorriente industrial hermético dual (16A IEC / 20A UL) 220-250V color azul (posición 6h).",
         {"Corriente": "16 A / 20 A", "PolosHilos": "2P / 3H", "Tension": "220-250 V AC (6h)", "ColorCodigo": "Azul", "GradoProteccion": "IP67"},
         "Maquinaria europea/americana en 220-240V AC, cuartos fríos y talleres."),
        ("C320P6WA", "Clavija Aérea Pin & Sleeve Hubbell-PRO C320P6WA 16/20A 2P/3H 220-250V Azul IP67",
         "Hubbell-PRO IEC 60309", "Clavija macho hermética IP67 dual 16/20A 220-250V en color azul estándar.",
         {"Corriente": "16 A / 20 A", "PolosHilos": "2P / 3H", "Tension": "220-250 V AC (6h)", "ColorCodigo": "Azul", "GradoProteccion": "IP67"},
         "Equipos monofásicos/bifásicos 220-240V en industria y comercio."),
        ("C320C6WA", "Conector Aéreo Hembra Hubbell-PRO C320C6WA 16/20A 2P/3H 220-250V Azul IP67",
         "Hubbell-PRO IEC 60309", "Conector volante hembra hermético IP67 16/20A 220-250V azul.",
         {"Corriente": "16 A / 20 A", "PolosHilos": "2P / 3H", "Tension": "220-250 V AC (6h)", "GradoProteccion": "IP67"},
         "Cables de extensión herméticos de 220-240V."),
        ("C420R7WA", "Toma Empotrable Pin & Sleeve Hubbell-PRO C420R7WA 20A 3P/4H 480V Rojo IP67",
         "Hubbell-PRO IEC 60309", "Tomacorriente trifásico hermético de 20A 3 polos 4 hilos para 480V AC color rojo (posición 7h).",
         {"Corriente": "20 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "ColorCodigo": "Rojo", "GradoProteccion": "IP67"},
         "Motores trifásicos de 440-480V, bandas transportadoras y plantas industriales."),
        ("C420P7WA", "Clavija Aérea Pin & Sleeve Hubbell-PRO C420P7WA 20A 3P/4H 480V Rojo IP67",
         "Hubbell-PRO IEC 60309", "Clavija macho trifásica hermética IP67 de 20A a 480V AC color rojo.",
         {"Corriente": "20 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "ColorCodigo": "Rojo", "GradoProteccion": "IP67"},
         "Equipos móviles trifásicos de 480V AC."),
        ("C420C7WA", "Conector Aéreo Hembra Hubbell-PRO C420C7WA 20A 3P/4H 480V Rojo IP67",
         "Hubbell-PRO IEC 60309", "Conector volante hembra trifásico hermético IP67 de 20A 480V.",
         {"Corriente": "20 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "GradoProteccion": "IP67"},
         "Extensiones industriales trifásicas de 480V."),
        ("HBL330R6W", "Toma Empotrable Pin & Sleeve HBL330R6W 30A 2P/3H 250V Azul IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente IEC hermético de servicio extra pesado para 30A a 250V AC.",
         {"Corriente": "30 A", "PolosHilos": "2P / 3H", "Tension": "250 V AC (6h)", "ColorCodigo": "Azul", "GradoProteccion": "IP67 / IP69K"},
         "Maquinaria industrial de 220-250V, cuartos de máquinas y HVAC."),
        ("HBL330P6W", "Clavija Aérea Pin & Sleeve HBL330P6W 30A 2P/3H 250V Azul IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho hermética de 30A 250V con pines de latón macizo y cuerpo de nylon súper resistente.",
         {"Corriente": "30 A", "PolosHilos": "2P / 3H", "Tension": "250 V AC (6h)", "GradoProteccion": "IP67"},
         "Conexión de equipos portátiles y generadores de 30A."),
        ("HBL330C6W", "Conector Aéreo Hembra Pin & Sleeve HBL330C6W 30A 2P/3H 250V Azul IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Conector volante hembra hermético de 30A 250V.",
         {"Corriente": "30 A", "PolosHilos": "2P / 3H", "Tension": "250 V AC (6h)", "GradoProteccion": "IP67"},
         "Acometidas flexibles de 30A en exteriores e industria."),
        ("HBL430R7W", "Toma Empotrable Pin & Sleeve HBL430R7W 30A 3P/4H 480V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente trifásico hermético IP67/IP69K para 30A a 480V AC.",
         {"Corriente": "30 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "ColorCodigo": "Rojo", "GradoProteccion": "IP67 / IP69K"},
         "Motores y maquinaria industrial de 440-480V en planta."),
        ("HBL430P7W", "Clavija Aérea Pin & Sleeve HBL430P7W 30A 3P/4H 480V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho trifásica hermética de 30A 480V.",
         {"Corriente": "30 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "GradoProteccion": "IP67"},
         "Alimentación trifásica portátil de 480V hasta 30A."),
        ("HBL430C7W", "Conector Aéreo Hembra Pin & Sleeve HBL430C7W 30A 3P/4H 480V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Conector volante hembra trifásico hermético de 30A 480V.",
         {"Corriente": "30 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "GradoProteccion": "IP67"},
         "Extensiones industriales trifásicas de 30A 480V."),
        ("HBL530R6W", "Toma Empotrable Pin & Sleeve HBL530R6W 30A 4P/5H 200-415V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente pentapolar (3F+N+T) hermético de 30A/32A 380-415V color rojo (6h).",
         {"Corriente": "30 A / 32 A", "PolosHilos": "4P / 5H (3F+N+T)", "Tension": "200/346 - 240/415 V AC (6h)", "ColorCodigo": "Rojo", "GradoProteccion": "IP67"},
         "Maquinaria industrial europea trifásica con neutro 380-415V."),
        ("HBL530P6W", "Clavija Aérea Pin & Sleeve HBL530P6W 30A 4P/5H 200-415V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho pentapolar hermética de 30A/32A 380-415V.",
         {"Corriente": "30 A / 32 A", "PolosHilos": "4P / 5H", "Tension": "200/346 - 240/415 V AC (6h)", "GradoProteccion": "IP67"},
         "Equipos industriales trifásicos con neutro 380-415V."),
        ("HBL530C6W", "Conector Aéreo Hembra Pin & Sleeve HBL530C6W 30A 4P/5H 200-415V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Conector volante hembra pentapolar hermético de 30A/32A 380-415V.",
         {"Corriente": "30 A / 32 A", "PolosHilos": "4P / 5H", "Tension": "200/346 - 240/415 V AC (6h)", "GradoProteccion": "IP67"},
         "Extensiones pentapolares herméticas de 30/32A."),
        ("HBL360R6W", "Toma Empotrable Pin & Sleeve HBL360R6W 60/63A 2P/3H 220-250V Azul IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente hermético de alta potencia 60/63A 220-250V con collarín de bloqueo roscado.",
         {"Corriente": "60 A / 63 A", "PolosHilos": "2P / 3H", "Tension": "220-250 V AC (6h)", "ColorCodigo": "Azul", "GradoProteccion": "IP67 / IP69K"},
         "Equipos de refrigeración, cargadores industriales y embarcaciones."),
        ("HBL360P6W", "Clavija Aérea Pin & Sleeve HBL360P6W 60/63A 2P/3H 220-250V Azul IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho hermética de 60/63A 220-250V.",
         {"Corriente": "60 A / 63 A", "PolosHilos": "2P / 3H", "Tension": "220-250 V AC (6h)", "GradoProteccion": "IP67"},
         "Conexión de cargas pesadas monofásicas/bifásicas de 60A."),
        ("HBL460R7W", "Toma Empotrable Pin & Sleeve HBL460R7W 60A 3P/4H 480V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente trifásico de alta potencia 60A 480V hermético IP67/IP69K.",
         {"Corriente": "60 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "ColorCodigo": "Rojo", "GradoProteccion": "IP67 / IP69K"},
         "Alimentación de motores pesados, soldadoras industriales y plantas de proceso."),
        ("HBL460P7W", "Clavija Aérea Pin & Sleeve HBL460P7W 60A 3P/4H 480V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho trifásica hermética de 60A 480V.",
         {"Corriente": "60 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "GradoProteccion": "IP67"},
         "Conexión industrial de 60A a 480V."),
        ("HBL460C7W", "Conector Aéreo Hembra Pin & Sleeve HBL460C7W 60A 3P/4H 480V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Conector volante hembra trifásico hermético de 60A 480V.",
         {"Corriente": "60 A", "PolosHilos": "3P / 4H", "Tension": "3F 480 V AC (7h)", "GradoProteccion": "IP67"},
         "Extensiones de alta corriente de 60A 480V."),
        ("HBL560R6W", "Toma Empotrable Pin & Sleeve HBL560R6W 60/63A 4P/5H 200-415V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Tomacorriente pentapolar hermético de 60/63A para sistemas trifásicos con neutro 380-415V.",
         {"Corriente": "60 A / 63 A", "PolosHilos": "4P / 5H (3F+N+T)", "Tension": "200/346 - 240/415 V AC (6h)", "ColorCodigo": "Rojo", "GradoProteccion": "IP67"},
         "Distribución industrial de 63A con neutro en fábricas y tableros principales."),
        ("HBL560P6W", "Clavija Aérea Pin & Sleeve HBL560P6W 60/63A 4P/5H 200-415V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho pentapolar hermética de 60/63A 380-415V.",
         {"Corriente": "60 A / 63 A", "PolosHilos": "4P / 5H", "Tension": "200/346 - 240/415 V AC (6h)", "GradoProteccion": "IP67"},
         "Acometidas de maquinaria europea de 63A."),
        ("HBLS4100R5W", "Toma Empotrable Switch-Rated Advantage™ HBLS4100R5W 100A 3P/4H 600V Negro IP69K Hubbell",
         "Advantage™ Switch-Rated", "Receptáculo IEC Pin & Sleeve con capacidad de desconexión bajo carga (Switch-Rated UL/NEC 430.109), apto para interrumpir corriente de motor hasta 50 HP.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "3F 600 V AC (5h)", "PotenciaMotor": "50 HP", "GradoProteccion": "IP67 / IP69K / UL Type 4X", "Caracteristica": "Switch-Rated (desconexión segura bajo carga)"},
         "Desconexión segura de motores grandes y maquinaria de proceso sin seccionador adicional."),
        ("HBLS4100C5W", "Conector Aéreo Switch-Rated Advantage™ HBLS4100C5W 100A 3P/4H 600V Hubbell",
         "Advantage™ Switch-Rated", "Conector volante hembra con capacidad de corte bajo carga de 100A 600V.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "3F 600 V AC (5h)", "PotenciaMotor": "50 HP", "GradoProteccion": "IP67 / IP69K"},
         "Acometidas desconectables seguras para equipos móviles de 100A."),
        ("HBL4100P5W", "Clavija Aérea Pin & Sleeve HBL4100P5W 100A 3P/4H 600V Negro IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho industrial de 100A 600V compatible con tomas HBLS4100R5W.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "3F 600 V AC (5h)", "GradoProteccion": "IP67"},
         "Alimentación trifásica de alta potencia hasta 100A."),
        ("HBLS4100R6W", "Toma Empotrable Switch-Rated Advantage™ HBLS4100R6W 100A 3P/4H 380-415V Rojo IP69K Hubbell",
         "Advantage™ Switch-Rated", "Receptáculo de corte bajo carga de 100A para redes trifásicas de 380-415V.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "380-415 V AC (6h)", "PotenciaMotor": "15 HP", "GradoProteccion": "IP67 / IP69K"},
         "Planta industrial, minería y puertos con operación bajo carga segura."),
        ("HBL4100P6W", "Clavija Aérea Pin & Sleeve HBL4100P6W 100A 3P/4H 380-415V Rojo IP67 Hubbell",
         "HBL® IEC Pin & Sleeve", "Clavija macho de 100A 380-415V con pines sólidos de latón y prensaestopa reforzado.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "380-415 V AC (6h)", "GradoProteccion": "IP67"},
         "Alimentadores trifásicos de 100A en industria pesada."),
        ("M4100R12", "Toma Empotrable Resistente a Corrosión M4100R12 100A 3P/4H 125/250V Amarillo Hubbell",
         "HBL® Corrosion Resistant", "Tomacorriente de 100A diseñado para ambientes extremadamente corrosivos con pines niquelados y tornillería inoxidable.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "125/250 V AC (12h)", "Color": "Amarillo Nylon Supertough", "Caracteristica": "Resistente a corrosión extrema"},
         "Puertos marítimos, muelles, plantas químicas y procesamiento de alimentos."),
        ("M4100P12", "Clavija Aérea Resistente a Corrosión M4100P12 100A 3P/4H 125/250V Amarillo Hubbell",
         "HBL® Corrosion Resistant", "Clavija macho de 100A 125/250V con pines niquelados y cuerpo de alta visibilidad resistente a químicos.",
         {"Corriente": "100 A", "PolosHilos": "3P / 4H", "Tension": "125/250 V AC (12h)", "Color": "Amarillo"},
         "Conexiones portuarias, muelles y plantas de lavado continuo."),
        ("BB2030N", "Caja Posterior No Metálica Angulada BB2030N para Pin & Sleeve 16/20/30/32A Hubbell",
         "HBL® IEC Pin & Sleeve", "Caja de montaje posterior angulada a 15° con entrada roscada 1\" NPT para tomas Pin & Sleeve de 16A a 32A.",
         {"Compatibilidad": "Tomas y bases 16A, 20A, 30A y 32A", "EntradaConduit": "1\" NPT", "Material": "Termoplástico resistente a corrosión"},
         "Montaje en pared o columna de tomacorrientes industriales IEC 60309."),
        ("BB60N", "Caja Posterior No Metálica Angulada BB60N para Pin & Sleeve 60/63A Hubbell",
         "HBL® IEC Pin & Sleeve", "Caja posterior angulada de alta capacidad para receptáculos Pin & Sleeve de 60A y 63A.",
         {"Compatibilidad": "Tomas y bases 60A y 63A", "Material": "Termoplástico no metálico"},
         "Instalación mural de puntos de conexión industriales de 60/63A."),
        ("BB100N", "Caja Posterior No Metálica Angulada BB100N para Pin & Sleeve 100/125A Hubbell",
         "HBL® IEC Pin & Sleeve", "Caja posterior industrial para tomas de 100A y 125A IEC 60309.",
         {"Compatibilidad": "Tomas y bases 100A y 125A", "Material": "Termoplástico industrial"},
         "Montaje de tomas de gran potencia de 100A en naves industriales."),
        ("PC60", "Tapa de Cierre Hermética PC60 para Clavijas Pin & Sleeve 60/63A Hubbell",
         "HBL® IEC Pin & Sleeve", "Capuchón protector hermético para sellar clavijas macho de 60A y 63A cuando están desconectadas.",
         {"Compatibilidad": "Clavijas e inlets de 60A y 63A", "GradoProteccion": "IP67"},
         "Protección contra polvo, golpes y humedad en cables desconectados."),
        ("PC100", "Tapa de Cierre Hermética PC100 para Clavijas Pin & Sleeve 100/125A Hubbell",
         "HBL® IEC Pin & Sleeve", "Capuchón sellador resistente a abuso mecánico para clavijas de 100A y 125A.",
         {"Compatibilidad": "Clavijas e inlets de 100A y 125A", "GradoProteccion": "IP67"},
         "Protección de conectores de alta corriente en exteriores.")
    ]
    for code, name, series, desc, specs, app in pin_sleeve:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Tomas y Conectores Industriales",
            "Family": "Conectores Pin & Sleeve (IEC 60309)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # A.4 Single Pole Cam-Type & Temporary Power - Sección I
    cam_type = [
        ("HBL15MBK", "Conector Unipolar Macho Cam-Type Serie 15 HBL15MBK 150A 600V Negro Hubbell",
         "Series 15 Cam-Type", "Conector unipolar separable de bloqueo rápido tipo leva (Cam-Type) para 150A 600V, cuerpo TPE negro para cable #8 a #2 AWG.",
         {"Corriente": "150 A máx.", "Tension": "600 V AC/DC", "CalibreCable": "#8 AWG a #2 AWG", "Color": "Negro (Fase)", "GradoProteccion": "UL Type 3R, 4X, 12", "Norma": "UL 1691"},
         "Distribución temporal de energía, bancos de carga, conciertos y generadores."),
        ("HBL15MR", "Conector Unipolar Macho Cam-Type Serie 15 HBL15MR 150A 600V Rojo Hubbell",
         "Series 15 Cam-Type", "Conector unipolar macho tipo leva 150A 600V color rojo para identificación de fase.",
         {"Corriente": "150 A máx.", "Tension": "600 V AC/DC", "CalibreCable": "#8 a #2 AWG", "Color": "Rojo (Fase)", "Norma": "UL 1691"},
         "Sistemas temporales de potencia, estudios y tableros móviles."),
        ("HBL15MGN", "Conector Unipolar Macho Cam-Type Serie 15 HBL15MGN 150A 600V Verde Hubbell",
         "Series 15 Cam-Type", "Conector unipolar macho tipo leva 150A 600V color verde para conductor de puesta a tierra.",
         {"Corriente": "150 A máx.", "Tension": "600 V AC/DC", "CalibreCable": "#8 a #2 AWG", "Color": "Verde (Tierra)", "Norma": "UL 1691"},
         "Conexión rápida de puesta a tierra en plantas móviles y eventos."),
        ("HBL15MW", "Conector Unipolar Macho Cam-Type Serie 15 HBL15MW 150A 600V Blanco Hubbell",
         "Series 15 Cam-Type", "Conector unipolar macho tipo leva 150A 600V color blanco para neutro.",
         {"Corriente": "150 A máx.", "Tension": "600 V AC/DC", "CalibreCable": "#8 a #2 AWG", "Color": "Blanco (Neutro)", "Norma": "UL 1691"},
         "Distribución eléctrica temporal con neutro identificado."),
        ("HBL300MBK", "Conector Unipolar Macho Cam-Type Serie 16 HBL300MBK 300A 600V Negro Hubbell",
         "Series 16 Cam-Type", "Conector unipolar macho de alta potencia 300A 600V en elastómero termoplástico TPE para cable #6 a 2/0 AWG.",
         {"Corriente": "300 A", "Tension": "600 V AC/DC", "CalibreCable": "#6 a 2/0 AWG", "Color": "Negro", "Norma": "UL 1691"},
         "Conexión de generadores de alquiler, bancos de prueba y distribución masiva."),
        ("HBL300FBK", "Conector Unipolar Hembra Cam-Type Serie 16 HBL300FBK 300A 600V Negro Hubbell",
         "Series 16 Cam-Type", "Conector unipolar hembra de 300A 600V compatible con línea Serie 16 para cable #6 a 2/0 AWG.",
         {"Corriente": "300 A", "Tension": "600 V AC/DC", "CalibreCable": "#6 a 2/0 AWG", "Color": "Negro", "Norma": "UL 1691"},
         "Acometidas de potencia de 300A en plantas móviles y emergencias."),
        ("HBL400MBK", "Conector Unipolar Macho Cam-Type Serie 16 HBL400MBK 400A 600V Negro Hubbell",
         "Series 16 Cam-Type", "Conector unipolar macho de servicio pesado para 400A a 600V en cables de calibre grueso (2/0 a 4/0 AWG).",
         {"Corriente": "400 A", "Tension": "600 V AC/DC", "CalibreCable": "2/0 a 4/0 AWG", "Color": "Negro", "Norma": "UL 1691"},
         "Grupos electrógenos de gran capacidad, minería, túneles y plantas industriales."),
        ("HBL400FBK", "Conector Unipolar Hembra Cam-Type Serie 16 HBL400FBK 400A 600V Negro Hubbell",
         "Series 16 Cam-Type", "Conector unipolar hembra de 400A 600V para acople rápido con clavijas HBL400M.",
         {"Corriente": "400 A", "Tension": "600 V AC/DC", "CalibreCable": "2/0 a 4/0 AWG", "Color": "Negro", "Norma": "UL 1691"},
         "Distribución eléctrica temporal de 400A por fase."),
        ("HBL400MR", "Conector Unipolar Macho Cam-Type Serie 16 HBL400MR 400A 600V Rojo Hubbell",
         "Series 16 Cam-Type", "Conector unipolar macho 400A 600V color rojo para identificación de fase.",
         {"Corriente": "400 A", "Tension": "600 V AC/DC", "CalibreCable": "2/0 a 4/0 AWG", "Color": "Rojo (Fase)"},
         "Tableros de transferencia rápida y bancos de carga."),
        ("HBL400FR", "Conector Unipolar Hembra Cam-Type Serie 16 HBL400FR 400A 600V Rojo Hubbell",
         "Series 16 Cam-Type", "Conector unipolar hembra 400A 600V color rojo para cables de potencia.",
         {"Corriente": "400 A", "Tension": "600 V AC/DC", "CalibreCable": "2/0 a 4/0 AWG", "Color": "Rojo (Fase)"},
         "Distribución trifásica temporal de alta capacidad."),
        ("HBL400MGN", "Conector Unipolar Macho Cam-Type Serie 16 HBL400MGN 400A 600V Verde Hubbell",
         "Series 16 Cam-Type", "Conector unipolar macho 400A color verde para línea de tierra de seguridad.",
         {"Corriente": "400 A", "Tension": "600 V AC/DC", "CalibreCable": "2/0 a 4/0 AWG", "Color": "Verde (Tierra)"},
         "Puesta a tierra de generadores y tableros temporales de gran potencia."),
        ("HBL400FGN", "Conector Unipolar Hembra Cam-Type Serie 16 HBL400FGN 400A 600V Verde Hubbell",
         "Series 16 Cam-Type", "Conector unipolar hembra 400A color verde para línea de tierra.",
         {"Corriente": "400 A", "Tension": "600 V AC/DC", "CalibreCable": "2/0 a 4/0 AWG", "Color": "Verde (Tierra)"},
         "Conexiones temporales con circuito de tierra continua."),
        ("SDSB1A", "Caja de Distribución Temporal Spider® II SDSB1A 50A 120/240V Hubbell",
         "Spider® II Temporary Power", "Centro de carga portátil resistente para obra con entrada Twist-Lock 50A (o 30A según configuración), 7 salidas protegidas GFCI de 20A 125V y 1 salida Twist-Lock de 30A 120/240V con protección por sobrecarga.",
         {"CorrienteEntrada": "30A/50A 120/240V AC", "Salidas": "7x 20A 125V Straight Blade + 1x 30A 120/240V Twist-Lock", "Proteccion": "GFCI integrado y protección de sobrecarga", "GradoProteccion": "UL Type 3R Exterior"},
         "Obras de construcción, astilleros, mantenimiento industrial y eventos masivos.")
    ]
    for code, name, series, desc, specs, app in cam_type:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Tomas y Conectores Industriales",
            "Family": "Conectores Unipolares Cam-Type y Energía Temporal",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # =========================================================================
    # B. MANIOBRA Y CONTROL INDUSTRIAL (Secciones E y G)
    # =========================================================================

    # B.1 Desconectadores de Seguridad Circuit-Lock en Gabinete NEMA 4X / IP69K
    disconnects = [
        ("HBLDS30", "Desconectador de Seguridad en Gabinete NEMA 4X Circuit-Lock® HBLDS30 30A 600V Hubbell",
         "Circuit-Lock® Non-Metallic", "Interruptor desconectador no fusible de 3 polos en gabinete inclinado no metálico PBT UL Type 4X / IP69K con manija roja bloqueable (Lockout/Tagout OSHA).",
         {"Polos": "3 Polos", "Corriente": "30 A", "TensionMax": "600 V AC", "SCCR": "10 kA (65 kA con fusibles Clase J 30A)", "GradoProteccion": "UL Type 4X, 12 / IP69K", "Seguridad": "Manija bloqueable OSHA LOTO"},
         "Aislamiento seguro a pie de máquina para motores, bombas y equipos en áreas de lavado o corrosivas."),
        ("HBLDS60", "Desconectador de Seguridad en Gabinete NEMA 4X Circuit-Lock® HBLDS60 60A 600V Hubbell",
         "Circuit-Lock® Non-Metallic", "Desconectador tripolar de 60A en gabinete inclinado resistente a lavado a alta presión e intemperie NEMA 4X / IP69K.",
         {"Polos": "3 Polos", "Corriente": "60 A", "TensionMax": "600 V AC", "SCCR": "10 kA (65 kA con fusibles Clase J)", "GradoProteccion": "UL Type 4X, 12 / IP69K"},
         "Seccionamiento local de motores trifásicos hasta 40-50 HP y transportadores."),
        ("HBLDS100", "Desconectador de Seguridad en Gabinete NEMA 4X Circuit-Lock® HBLDS100 100A 600V Hubbell",
         "Circuit-Lock® Non-Metallic", "Desconectador tripolar de alta corriente 100A en gabinete PBT resistente a UV, químicos y lavado intenso IP69K.",
         {"Polos": "3 Polos", "Corriente": "100 A", "TensionMax": "600 V AC", "SCCR": "10 kA (65 kA con fusibles Clase J 100A)", "GradoProteccion": "UL Type 4X, 12 / IP69K"},
         "Seccionamiento principal en plantas de alimentos, bebidas, químicas y HVAC."),
        ("HBLDS30AC", "Desconectador Circuit-Lock® HBLDS30AC 30A 600V con Contacto Auxiliar NEMA 4X Hubbell",
         "Circuit-Lock® Non-Metallic", "Desconectador de 30A equipado con contacto auxiliar HBLAC1 (apertura adelantada / cierre retardado) para señalización o control.",
         {"Polos": "3 Polos + Contacto Auxiliar HBLAC1", "Corriente": "30 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Enclavamiento de seguridad con PLC o circuito de control al abrir el seccionador."),
        ("HBLDS60AC", "Desconectador Circuit-Lock® HBLDS60AC 60A 600V con Contacto Auxiliar NEMA 4X Hubbell",
         "Circuit-Lock® Non-Metallic", "Desconectador de 60A con contacto auxiliar integrado en gabinete hermético IP69K.",
         {"Polos": "3 Polos + Contacto Auxiliar", "Corriente": "60 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Sistemas automatizados que requieren confirmación de estado abierto/cerrado."),
        ("HBLDS100AC", "Desconectador Circuit-Lock® HBLDS100AC 100A 600V con Contacto Auxiliar NEMA 4X Hubbell",
         "Circuit-Lock® Non-Metallic", "Desconectador de 100A con contacto auxiliar incorporado en envolvente hermética NEMA 4X.",
         {"Polos": "3 Polos + Contacto Auxiliar", "Corriente": "100 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Motores grandes con enclavamiento de arranque hacia tablero central."),
        ("HBLDS30VFD", "Desconectador para Variadores Circuit-Lock® HBLDS30VFD 30A 600V NEMA 4X Hubbell",
         "Circuit-Lock® VFD", "Desconectador de 30A optimizado para variadores de frecuencia (VFD): su contacto auxiliar de apertura anticipada envía señal de paro al variador antes de abrir los polos de potencia.",
         {"Polos": "3 Polos + Auxiliar Break-Before-Break VFD", "Corriente": "30 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Aislamiento seguro en la salida de variadores de velocidad (VFD) sin dañar la etapa IGBT."),
        ("HBLDS60VFD", "Desconectador para Variadores Circuit-Lock® HBLDS60VFD 60A 600V NEMA 4X Hubbell",
         "Circuit-Lock® VFD", "Desconectador de 60A diseñado para instalación entre variador de frecuencia y motor trifásico.",
         {"Polos": "3 Polos + Auxiliar VFD", "Corriente": "60 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Protección y mantenimiento seguro de motores comandados por variadores hasta 60A."),
        ("HBLDS100VFD", "Desconectador para Variadores Circuit-Lock® HBLDS100VFD 100A 600V NEMA 4X Hubbell",
         "Circuit-Lock® VFD", "Desconectador de 100A con contacto auxiliar adelantado dedicado a aplicaciones con variadores de frecuencia.",
         {"Polos": "3 Polos + Auxiliar VFD", "Corriente": "100 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Grandes motores comandados por VFD en bandas, extractores y bombeo."),
        ("HBLDS30J", "Desconectador Circuit-Lock® con Selector Jog HBLDS30J 30A 600V NEMA 4X Hubbell",
         "Circuit-Lock® Jog Switch", "Desconectador de 30A con interruptor momentáneo de avance paso a paso (Jog) integrado en la cubierta para pruebas de limpieza o alineación.",
         {"Polos": "3 Polos + Botón Jog", "Corriente": "30 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Transportadores en plantas de alimentos que requieren movimiento por pulsos durante el lavado."),
        ("HBLDS60J", "Desconectador Circuit-Lock® con Selector Jog HBLDS60J 60A 600V NEMA 4X Hubbell",
         "Circuit-Lock® Jog Switch", "Desconectador de 60A en gabinete NEMA 4X con interruptor Jog incorporado.",
         {"Polos": "3 Polos + Botón Jog", "Corriente": "60 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Líneas de empaque y bandas transportadoras industriales."),
        ("HBLDS100J", "Desconectador Circuit-Lock® con Selector Jog HBLDS100J 100A 600V NEMA 4X Hubbell",
         "Circuit-Lock® Jog Switch", "Desconectador de 100A en envolvente inclinada IP69K con función Jog integrada.",
         {"Polos": "3 Polos + Botón Jog", "Corriente": "100 A", "TensionMax": "600 V AC", "GradoProteccion": "UL Type 4X / IP69K"},
         "Maquinaria pesada de procesamiento con requerimiento de posicionamiento local.")
    ]
    for code, name, series, desc, specs, app in disconnects:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Maniobra y Control Industrial",
            "Family": "Desconectadores de Seguridad en Gabinete (Circuit-Lock)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # B.2 Interruptores Industriales de Palanca (Toggle Switches Extra Heavy Duty) - Sección E
    switches = [
        ("HBL1201", "Interruptor Industrial de Palanca Unipolar HBL1201 15A 120/277V Café Hubbell",
         "HBL® Extra Heavy Duty Switches", "Interruptor de palanca unipolar de especificación extra pesada para 15A a 120-277V AC con cableado posterior y lateral.",
         {"Polos": "1 Polo (Unipolar)", "Corriente": "15 A", "Tension": "120/277 V AC", "Color": "Café", "Grado": "Extra Heavy Duty Industrial"},
         "Control de iluminación industrial fluorescente/LED en 120V o 277V y pequeñas cargas."),
        ("HBL1201I", "Interruptor Industrial de Palanca Unipolar HBL1201I 15A 120/277V Marfil Hubbell",
         "HBL® Extra Heavy Duty Switches", "Interruptor unipolar de uso extra pesado color marfil para 15A 120/277V AC.",
         {"Polos": "1 Polo", "Corriente": "15 A", "Tension": "120/277 V AC", "Color": "Marfil"},
         "Edificios comerciales, hospitales, escuelas y naves industriales."),
        ("HBL1202", "Interruptor Industrial de Palanca Bipolar HBL1202 15A 120/277V Café Hubbell",
         "HBL® Extra Heavy Duty Switches", "Interruptor bipolar de doble corte para circuitos bifásicos de 15A hasta 277V AC.",
         {"Polos": "2 Polos (Bipolar)", "Corriente": "15 A", "Tension": "120/277 V AC", "Color": "Café"},
         "Desconexión simultánea de dos fases en equipos de calefacción, bombas o iluminación 220V."),
        ("HBL1203", "Interruptor Industrial Conmutador 3 Vías HBL1203 15A 120/277V Café Hubbell",
         "HBL® Extra Heavy Duty Switches", "Interruptor conmutador de tres vías grado industrial para control desde dos puntos.",
         {"Tipo": "3 Vías (Three Way)", "Corriente": "15 A", "Tension": "120/277 V AC", "Color": "Café"},
         "Pasillos largos, escaleras industriales y bodegas con doble punto de encendido."),
        ("HBL1221IL", "Interruptor Industrial Iluminado HBL1221IL 20A 120/277V Marfil Hubbell",
         "HBL® Extra Heavy Duty Switches", "Interruptor unipolar de 20A con piloto luminoso en la palanca que enciende cuando la carga está apagada (fácil localización en oscuridad).",
         {"Polos": "1 Polo Iluminado", "Corriente": "20 A", "Tension": "120/277 V AC", "Color": "Marfil", "Indicador": "Luz en palanca (ON con carga OFF)"},
         "Cuartos oscuros, pasillos técnicos, salas mecánicas y salidas de emergencia."),
        ("HBL1223IL", "Interruptor Conmutador 3 Vías Iluminado HBL1223IL 20A 120/277V Marfil Hubbell",
         "HBL® Extra Heavy Duty Switches", "Conmutador de 3 vías grado industrial para 20A con palanca iluminada de nylon.",
         {"Tipo": "3 Vías Iluminado", "Corriente": "20 A", "Tension": "120/277 V AC", "Color": "Marfil"},
         "Control de circuitos de iluminación comercial de 20A desde dos ubicaciones.")
    ]
    for code, name, series, desc, specs, app in switches:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Maniobra y Control Industrial",
            "Family": "Interruptores Industriales de Palanca",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # =========================================================================
    # C. PROTECCIÓN ELÉCTRICA, HOSPITALARIO Y CALIDAD DE ENERGÍA (Secciones M, N, O)
    # =========================================================================

    # C.1 GFCI & AFCI - Sección M
    gfci_afci = [
        ("GFR15", "Tomacorriente Dúplex GFCI AUTOGUARD® GFR15 15A 125V Café Hubbell",
         "AUTOGUARD® GFCI", "Tomacorriente con interruptor de circuito por falla a tierra (GFCI) con autocomprobación automática AUTOGUARD® y corte de energía si falla la protección.",
         {"ConfiguracionNEMA": "5-15R (2P/3H)", "Corriente": "15 A (20A Feed-Thru)", "Tension": "125 V AC", "UmbralDisparo": "4 a 6 mA en 0.025 s", "Color": "Café", "Normas": "UL 943 Clase A, UL 498"},
         "Protección personal contra electrocución en baños, cocinas, laboratorios y tomas húmedas."),
        ("GFR15GRY", "Tomacorriente Dúplex GFCI AUTOGUARD® GFR15GRY 15A 125V Gris Hubbell",
         "AUTOGUARD® GFCI", "Tomacorriente GFCI comercial/industrial de 15A color gris con tecnología patentada de autoprueba continua.",
         {"ConfiguracionNEMA": "5-15R", "Corriente": "15 A", "Tension": "125 V AC", "UmbralDisparo": "4 a 6 mA", "Color": "Gris"},
         "Talleres, áreas de mantenimiento y tableros auxiliares."),
        ("GFR15BLK", "Tomacorriente Dúplex GFCI AUTOGUARD® GFR15BLK 15A 125V Negro Hubbell",
         "AUTOGUARD® GFCI", "Tomacorriente GFCI dúplex de 15A color negro con abrazadera de cableado posterior.",
         {"ConfiguracionNEMA": "5-15R", "Corriente": "15 A", "Tension": "125 V AC", "Color": "Negro"},
         "Estudios, racks, teatros y tableros oscuros."),
        ("GFRST15U", "Tomacorriente GFCI Ensamblado USA AUTOGUARD® GFRST15U 15A 125V Café Hubbell",
         "AUTOGUARD® GFCI", "Tomacorriente GFCI de alta durabilidad con resistencia a la corrosión y tarjeta recubierta (conformal coating) contra humedad y polvo.",
         {"ConfiguracionNEMA": "5-15R", "Corriente": "15 A", "Tension": "125 V AC", "Caracteristica": "Tarjeta electrónica protegida (UL 943 polvo/corrosión)"},
         "Proyectos institucionales y gubernamentales con especificación BAA / Heavy Duty."),
        ("GFR20", "Tomacorriente Dúplex GFCI AUTOGUARD® GFR20 20A 125V Café Hubbell",
         "AUTOGUARD® GFCI", "Tomacorriente GFCI dúplex de 20A 125V con autocomprobación continua AUTOGUARD® y capacidad de alimentación aguas abajo (20A Feed-Thru).",
         {"ConfiguracionNEMA": "5-20R (2P/3H)", "Corriente": "20 A", "Tension": "125 V AC", "UmbralDisparo": "4 a 6 mA", "Normas": "UL 943 Clase A"},
         "Cocinas industriales, lavanderías, talleres y circuitos derivados de 20A."),
        ("GFSG8200GRY", "Tomacorriente GFCI Grado Hospitalario TR/WR GFSG8200GRY 15A 125V Gris Hubbell",
         "AUTOGUARD® Hospital Grade", "Tomacorriente GFCI grado hospitalario resistente a manipulación (Tamper-Resistant) e intemperie (Weather-Resistant) con puente de acero/latón niquelado.",
         {"ConfiguracionNEMA": "5-15R", "Corriente": "15 A", "Tension": "125 V AC", "Grado": "Hospital Grade TR/WR", "Color": "Gris", "Normas": "UL 943 Clase A, UL 498 Hospital"},
         "Hospitales, clínicas, laboratorios clínicos y áreas médicas cercanas a lavabos."),
        ("GFSG8300W", "Tomacorriente GFCI Grado Hospitalario TR/WR GFSG8300W 20A 125V Blanco Hubbell",
         "AUTOGUARD® Hospital Grade", "Tomacorriente GFCI grado hospitalario de 20A color blanco resistente a polvo, humedad y corrosión con LED indicador de estado.",
         {"ConfiguracionNEMA": "5-20R", "Corriente": "20 A", "Tension": "125 V AC", "Grado": "Hospital Grade TR/WR", "Color": "Blanco", "Normas": "UL 943 Clase A, UL 498"},
         "Áreas húmedas de hospitales, consultorios odontológicos y laboratorios farmacéuticos."),
        ("AFR15TRBK", "Tomacorriente Contra Falla de Arco AFCI AFR15TRBK 15A 125V Negro Hubbell",
         "Hubbell AFCI", "Tomacorriente interruptor contra falla de arco eléctrico (AFCI) Tamper-Resistant de 15A 125V para prevenir incendios por arcos serie o paralelo.",
         {"ConfiguracionNEMA": "5-15R", "Corriente": "15 A", "Tension": "125 V AC", "Proteccion": "Arc Fault (AFCI) serie y paralelo", "Color": "Negro", "Normas": "UL 1699A, NEC"},
         "Remodelaciones y protección contra incendio eléctrico en dormitorios, oficinas y edificios comerciales."),
        ("AFR20TRBK", "Tomacorriente Contra Falla de Arco AFCI AFR20TRBK 20A 125V Negro Hubbell",
         "Hubbell AFCI", "Tomacorriente AFCI de 20A 125V Tamper-Resistant con LED verde indicador de encendido y autoverificación.",
         {"ConfiguracionNEMA": "5-20R", "Corriente": "20 A", "Tension": "125 V AC", "Proteccion": "Arc Fault (AFCI)", "Color": "Negro", "Normas": "UL 1699A"},
         "Circuitos de 20A en instalaciones comerciales, clínicas y residenciales de alta seguridad.")
    ]
    for code, name, series, desc, specs, app in gfci_afci:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Tomacorrientes de Falla a Tierra y Arco (GFCI / AFCI)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # C.2 Grado Hospitalario UL 498 - Sección N
    hospital = [
        ("HBL8200GY", "Tomacorriente Dúplex Grado Hospitalario HBL8200GY 15A 125V Gris Hubbell",
         "HBL® Hospital Grade", "Tomacorriente dúplex extra pesado Grado Hospitalario (punto verde) con sistema de puesta a tierra redundante de 4 puntos y contactos bypass niquelados.",
         {"ConfiguracionNEMA": "5-15R", "Corriente": "15 A", "Tension": "125 V AC", "Grado": "Hospital Grade (UL 498 Punto Verde)", "Color": "Gris"},
         "Habitaciones de hospital, salas de diagnóstico y equipamiento médico de 15A."),
        ("HBL8210GY", "Tomacorriente Sencillo Grado Hospitalario HBL8210GY 15A 125V Gris Hubbell",
         "HBL® Hospital Grade", "Tomacorriente sencillo grado hospitalario de 15A diseñado para retención superior de clavija y mínima elevación térmica.",
         {"ConfiguracionNEMA": "5-15R Sencillo", "Corriente": "15 A", "Tension": "125 V AC", "Grado": "Hospital Grade", "Color": "Gris"},
         "Circuitos dedicados de monitores médicos, bombas de infusión y camillas."),
        ("HBL8300GY", "Tomacorriente Dúplex Grado Hospitalario HBL8300GY 20A 125V Gris Hubbell",
         "HBL® Hospital Grade", "Tomacorriente dúplex grado hospitalario de 20A 125V de servicio extra pesado para áreas críticas de salud.",
         {"ConfiguracionNEMA": "5-20R", "Corriente": "20 A", "Tension": "125 V AC", "Grado": "Hospital Grade (UL 498)", "Color": "Gris"},
         "UCI, quirófanos, urgencias y equipos de imagenología médica."),
        ("HBL8300SGA", "Tomacorriente Grado Hospitalario Supresor de Picos HBL8300SGA 20A 125V Azul Hubbell",
         "HBL® Hospital Grade Surge", "Tomacorriente dúplex grado hospitalario de 20A con supresor de sobretensiones transitorias integrado y alarma acústica/LED de protección.",
         {"ConfiguracionNEMA": "5-20R", "Corriente": "20 A", "Tension": "125 V AC", "Grado": "Hospital Grade con SPD integrado", "Color": "Azul"},
         "Equipos médicos electrónicos sensibles, ecógrafos y estaciones de enfermería."),
        ("SNAP8210W", "Tomacorriente Sencillo SNAPConnect® Grado Hospitalario SNAP8210W 15A 125V Blanco Hubbell",
         "SNAPConnect® Hospital Grade", "Tomacorriente modular SNAPConnect® de 15A grado hospitalario que reduce tiempos de instalación mediante conector rápido libre de tornillos expuestos.",
         {"ConfiguracionNEMA": "5-15R Sencillo", "Corriente": "15 A", "Tension": "125 V AC", "Conexion": "Modular SNAPConnect®", "Color": "Blanco"},
         "Proyectos hospitalarios modulares y renovaciones rápidas en áreas clínicas."),
        ("SNAP8310W", "Tomacorriente Sencillo SNAPConnect® Grado Hospitalario SNAP8310W 20A 125V Blanco Hubbell",
         "SNAPConnect® Hospital Grade", "Tomacorriente sencillo grado hospitalario de 20A con conexión modular rápida SNAPConnect®.",
         {"ConfiguracionNEMA": "5-20R Sencillo", "Corriente": "20 A", "Tension": "125 V AC", "Conexion": "Modular SNAPConnect®", "Color": "Blanco"},
         "Instalaciones hospitalarias de 20A y centros quirúrgicos."),
        ("HBL4MGRPT6", "Regleta Médica 4 Tomas UL 2930 HBL4MGRPT6 15A 125V con Supresor Hubbell",
         "Healthcare Outlet Assembly (HCOA)", "Conjunto de 4 tomacorrientes grado hospitalario certificado UL 2930 para áreas de cuidado de pacientes, con supresión de picos L-N, tapas abatibles y cable 12/3 AWG de 6 pies.",
         {"Tomas": "4 salidas 15A 125V", "Cable": "6 pies (1.8 m) 12/3 AWG clavija 90°", "Proteccion": "Supresor L-N con LED verde + tapas Tamper-Resistant", "Norma": "UL 2930 / UL 1363A"},
         "Carros médicos móviles, monitores de cabecera y áreas de cuidado de pacientes."),
        ("HBL6MG620", "Regleta Médica 6 Tomas UL 2930 HBL6MG620 20A 125V con Supresor Hubbell",
         "Healthcare Outlet Assembly (HCOA)", "Regleta médica de 6 tomas de 20A 125V aprobada bajo norma UL 2930 con protección contra sobretensiones y cable 12/3 AWG.",
         {"Tomas": "6 salidas 20A 125V", "Cable": "6 pies (1.8 m) 12/3 AWG clavija 90°", "Proteccion": "Supresor de picos integrado", "Norma": "UL 2930"},
         "Estaciones médicas de alta demanda eléctrica en hospitales y clínicas.")
    ]
    for code, name, series, desc, specs, app in hospital:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Instalaciones Eléctricas y Conectividad",
            "Family": "Dispositivos Grado Hospitalario (Hospital Grade)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # C.3 Supresores de Sobretensiones SpikeShield 132kA - Sección O
    spds = [
        ("HBL3P132S", "Supresor de Sobretensiones SpikeShield® HBL3P132S 132kA 120/240V 1F Gabinete Acero Hubbell",
         "SpikeShield® 132kA", "Dispositivo supresor de sobretensiones transitorias (SPD) Tipo 1/Tipo 2 UL 1449 5ta edición de 132 kA pico en gabinete metálico NEMA 12/3R/4 con LED y alarma sonora.",
         {"CapacidadPico": "132 kA", "TensionSistema": "120/240 V AC Monofásico (3 hilos + tierra)", "Tipo": "UL 1449 5ta Ed. Tipo 1 (apto Tipo 2)", "Gabinete": "Acero NEMA 12, 3R, 4"},
         "Protección de acometidas y subtableros monofásicos/bifásicos en industria y comercio."),
        ("HBL4P132S", "Supresor de Sobretensiones SpikeShield® HBL4P132S 132kA 120/208V 3F Estrella Gabinete Acero Hubbell",
         "SpikeShield® 132kA", "Supresor de picos trifásico estrella 120/208V de 132 kA por fase con fusible térmico en MOVs y diagnóstico visual/sonoro.",
         {"CapacidadPico": "132 kA", "TensionSistema": "120/208 V AC 3F Estrella (4 hilos + tierra)", "Tipo": "UL 1449 5ta Ed. Tipo 1", "Gabinete": "Acero NEMA 12, 3R, 4"},
         "Tableros principales comerciales, data centers y edificios en red 208/120V."),
        ("HBL5P132S", "Supresor de Sobretensiones SpikeShield® HBL5P132S 132kA 240V Delta Gabinete Acero Hubbell",
         "SpikeShield® 132kA", "Supresor industrial de 132 kA para sistemas trifásicos Delta 240V AC.",
         {"CapacidadPico": "132 kA", "TensionSistema": "240 V AC 3F Delta", "Tipo": "UL 1449 Tipo 1", "Gabinete": "Acero NEMA 12, 3R, 4"},
         "Tableros industriales Delta de 240V sin neutro."),
        ("HBL8P132S", "Supresor de Sobretensiones SpikeShield® HBL8P132S 132kA 277/480V 3F Estrella Gabinete Acero Hubbell",
         "SpikeShield® 132kA", "Supresor de sobretensiones de 132 kA para tableros industriales 277/480V estrella con envolvente metálica NEMA 4.",
         {"CapacidadPico": "132 kA", "TensionSistema": "277/480 V AC 3F Estrella (4 hilos + tierra)", "Tipo": "UL 1449 5ta Ed. Tipo 1", "Gabinete": "Acero NEMA 12, 3R, 4"},
         "Protección de variadores de frecuencia (VFD), CNC y tableros principales 480V."),
        ("HBL8P132NM", "Supresor de Sobretensiones SpikeShield® HBL8P132NM 132kA 277/480V 3F Gabinete Policarbonato NEMA 4X Hubbell",
         "SpikeShield® 132kA", "Supresor de 132 kA para 277/480V alojado en gabinete no metálico de policarbonato resistente a corrosión NEMA 4X.",
         {"CapacidadPico": "132 kA", "TensionSistema": "277/480 V AC 3F Estrella", "Tipo": "UL 1449 Tipo 1", "Gabinete": "Policarbonato NEMA 4X"},
         "Plantas químicas, áreas costeras y tableros exteriores de 480V."),
        ("HBL9P132S", "Supresor de Sobretensiones SpikeShield® HBL9P132S 132kA 480V Delta Gabinete Acero Hubbell",
         "SpikeShield® 132kA", "Supresor industrial de 132 kA para redes 480V Delta en gabinete de acero.",
         {"CapacidadPico": "132 kA", "TensionSistema": "480 V AC 3F Delta", "Tipo": "UL 1449 Tipo 1", "Gabinete": "Acero NEMA 12, 3R, 4"},
         "Motores y maquinaria pesada alimentada en 480V Delta."),
        ("HBL10P132S", "Supresor de Sobretensiones SpikeShield® HBL10P132S 132kA 347/600V 3F Estrella Gabinete Acero Hubbell",
         "SpikeShield® 132kA", "Supresor de picos de 132 kA para sistemas industriales de 347/600V AC.",
         {"CapacidadPico": "132 kA", "TensionSistema": "347/600 V AC 3F Estrella", "Tipo": "UL 1449 Tipo 1", "Gabinete": "Acero NEMA 12, 3R, 4"},
         "Sistemas de potencia de 600V en minería e industria pesada.")
    ]
    for code, name, series, desc, specs, app in spds:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección Eléctrica y Regulación",
            "Family": "Supresores de Sobretensiones (SPD)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # =========================================================================
    # D. INSTALACIONES ELÉCTRICAS, CAJAS DE PISO Y GESTIÓN DE CABLES (P, Q, Y)
    # =========================================================================

    # D.1 Tapas Intemperie y Cajas de Piso SystemOne - Secciones P y Q
    enclosures_covers = [
        ("HBL5221", "Tapa Intemperie Termoplástica Dúplex Vertical HBL5221 Gris para Caja FS/FD Hubbell",
         "Weatherproof Covers", "Tapa abatible termoplástica gris con empaque para montaje vertical en cajas FS/FD protegiendo tomacorrientes dúplex.",
         {"Montaje": "Vertical en caja FS/FD", "Material": "Termoplástico gris", "Dimensiones": "115.8 x 73.4 x 27.4 mm"},
         "Protección contra lluvia y polvo en tomas exteriores industriales."),
        ("HBL52CM21", "Tapa Intemperie Termoplástica Dúplex Vertical HBL52CM21 Amarilla Alta Visibilidad Hubbell",
         "Weatherproof Covers", "Tapa protectora abatible color amarillo de alta visibilidad para montaje en caja FS/FD.",
         {"Montaje": "Vertical en caja FS/FD", "Material": "Termoplástico amarillo resistente a corrosión"},
         "Áreas industriales marinas y exteriores con identificación de seguridad."),
        ("HBL5205WO", "Tapa Intemperie Aluminio Fundido Dúplex Horizontal HBL5205WO Hubbell",
         "Weatherproof Covers", "Tapa robusta de fundición de aluminio para montaje horizontal sobre dispositivo dúplex en intemperie.",
         {"Montaje": "Horizontal sobre dispositivo", "Material": "Aluminio fundido", "Dimensiones": "73.2 x 115.8 x 20.1 mm"},
         "Instalaciones industriales sujetas a impacto mecánico en exteriores."),
        ("RW5420CG", "Tapa Empotrable En-Uso Extra Duty RW5420CG Transparente/Gris NEMA 3R Hubbell",
         "EXTRA DUTY® While-In-Use", "Cubierta empotrable impermeable While-In-Use (protege mientras la clavija está conectada), cumple NEC 406.9(B) y NEMA 3R, incluye caja eléctrica.",
         {"Capacidad": "1 Gang (Dúplex, GFCI o sencillo)", "Color": "Tapa transparente / carcasa gris", "GradoProteccion": "NEMA 3R / NEC Extra Duty While-In-Use"},
         "Fachadas comerciales y residenciales donde se requiere conexión permanente al exterior con perfil plano."),
        ("RW5420CW", "Tapa Empotrable En-Uso Extra Duty RW5420CW Transparente/Blanco NEMA 3R Hubbell",
         "EXTRA DUTY® While-In-Use", "Cubierta empotrable While-In-Use Extra Duty color blanco/transparente con compatibilidad universal para placas duplex, GFCI y sencillas.",
         {"Capacidad": "1 Gang", "Color": "Tapa transparente / carcasa blanca", "GradoProteccion": "NEMA 3R / Extra Duty"},
         "Muros exteriores blancos, terrazas, jardines y alumbrado decorativo."),
        ("CFB4G30CI", "Caja de Piso de Hierro Fundido 4-Gang SystemOne CFB4G30CI para Concreto Hubbell",
         "SystemOne Floor Boxes", "Caja empotrable de piso de 4 compartimentos (4-Gang) en hierro fundido para vaciado en losa de concreto sobre terreno (On-Grade), profundidad de vaciado 4\".",
         {"Capacidad": "4-Gang (30 pulg³ por compartimento)", "Material": "Hierro fundido resistente a corrosión", "ProfundidadVaciado": "4.00\" (101.6 mm)", "AplicacionLosa": "On-Grade (sobre suelo)"},
         "Oficinas corporativas, salas de conferencias, aeropuertos y bancos con salidas de energía y datos en piso."),
        ("CFB4G30PFBE", "Caja de Piso PVC 4-Gang SystemOne CFB4G30PFBE para Concreto Hubbell",
         "SystemOne Floor Boxes", "Caja empotrable en piso de concreto de 4 compartimentos fabricada en PVC de alta capacidad (51 pulg³ por compartimento) totalmente ajustable.",
         {"Capacidad": "4-Gang (51 pulg³ por compartimento)", "Material": "Base PVC", "ProfundidadVaciado": "3.75\" recomendada (3.25\" mín.)", "AplicacionLosa": "On-Grade"},
         "Centros comerciales, auditorios y oficinas con requerimientos de energía y voz/datos en piso.")
    ]
    for code, name, series, desc, specs, app in enclosures_covers:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Instalaciones Eléctricas y Conectividad",
            "Family": "Tapas Intemperie y Cajas de Piso",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # D.2 Mallas Sujetacables y Prensaestopas Kellems - Sección Y
    kellems = [
        ("02201037", "Malla de Soporte Ojo Desfasado Bronce Estañado Kellems® 02201037 (0.50\"-0.62\") Hubbell",
         "Kellems® Support Grips", "Malla tejida de soporte de ojo desfasado en bronce estañado, malla cerrada de tejido simple para cables de 0.50\" a 0.62\" (12.7-15.7 mm).",
         {"RangoDiametroCable": "0.50\" a 0.62\" (12.7 a 15.7 mm)", "Material": "Bronce estañado", "ResistenciaRuptura": "530 lbs", "CargaTrabajo": "53 lbs", "LongitudMalla": "10\" (25.4 cm)"},
         "Soporte vertical permanente de cables eléctricos en ductos, pozos y estructuras."),
        ("02401037", "Malla de Soporte Ojo Desfasado Acero Inoxidable Kellems® 02401037 (0.50\"-0.62\") Hubbell",
         "Kellems® Support Grips", "Malla de soporte en acero inoxidable de alta resistencia mecánica (1,370 lbs de ruptura) para cables de 0.50\" a 0.62\".",
         {"RangoDiametroCable": "0.50\" a 0.62\" (12.7 a 15.7 mm)", "Material": "Acero Inoxidable", "ResistenciaRuptura": "1,370 lbs", "CargaTrabajo": "137 lbs", "LongitudMalla": "10\" (25.4 cm)"},
         "Suspensión de cables en ambientes corrosivos, torres, minas y refinerías."),
        ("07401043", "Prensaestopa con Malla Deluxe Cord Grip Kellems® 07401043 1/2\" NPT Hembra (0.375\"-0.500\") Hubbell",
         "Kellems® Deluxe Cord Grips", "Conector prensaestopa recto rosca hembra 1/2\" NPT con malla de acero inoxidable que alivia tensión mecánica, controla el radio de curvatura y sella contra líquidos.",
         {"Rosca": "1/2\" NPT Hembra Recta", "RangoCable": "0.375\" a 0.500\" (9.5 a 12.7 mm)", "TamanoForma": "F2", "Malla": "Acero Inoxidable anti-extracción"},
         "Conexión de cables flexibles a tableros, motores, bombas y botoneras colgantes."),
        ("07401045", "Prensaestopa con Malla Deluxe Cord Grip Kellems® 07401045 1/2\" NPT Hembra (0.500\"-0.625\") Hubbell",
         "Kellems® Deluxe Cord Grips", "Conector prensaestopa rosca hembra 1/2\" NPT con malla antideslizante de acero inoxidable para cable de 12.7 a 15.9 mm.",
         {"Rosca": "1/2\" NPT Hembra Recta", "RangoCable": "0.500\" a 0.625\" (12.7 a 15.9 mm)", "TamanoForma": "F2"},
         "Máquinas herramienta, cajas de empalme industriales y equipos sujetos a vibración."),
        ("07401052", "Prensaestopa con Malla Deluxe Cord Grip Kellems® 07401052 3/4\" NPT Hembra (0.500\"-0.625\") Hubbell",
         "Kellems® Deluxe Cord Grips", "Prensaestopa hermético a líquidos con malla inoxidable en rosca hembra 3/4\" NPT.",
         {"Rosca": "3/4\" NPT Hembra Recta", "RangoCable": "0.500\" a 0.625\" (12.7 a 15.9 mm)", "TamanoForma": "F2"},
         "Acometidas flexibles a equipos de procesamiento, bombas y tableros NEMA 4/4X."),
        ("07401053", "Prensaestopa con Malla Deluxe Cord Grip Kellems® 07401053 3/4\" NPT Hembra (0.625\"-0.750\") Hubbell",
         "Kellems® Deluxe Cord Grips", "Prensaestopa hermético de 3/4\" NPT rosca hembra con malla de acero inoxidable para cables gruesos hasta 19.0 mm.",
         {"Rosca": "3/4\" NPT Hembra Recta", "RangoCable": "0.625\" a 0.750\" (15.9 a 19.0 mm)", "TamanoForma": "F4"},
         "Conexión robusta de motores y maquinaria industrial pesada."),
        ("073031200", "Prensaestopa Antipolvo Kellems® 073031200 1/2\" NPT Aluminio/Acero Galvanizado (0.24\"-0.32\") Hubbell",
         "Kellems® Strain Relief Grips", "Conector de alivio de tensión hermético al polvo con racor de aluminio y malla de acero galvanizado para cable de 6.1 a 8.1 mm.",
         {"Rosca": "1/2\" NPT", "RangoCable": "0.24\" a 0.32\" (6.1 a 8.1 mm)", "LongitudMalla": "3.25\" (8.25 cm)", "Material": "Racor Aluminio / Malla Acero Galvanizado"},
         "Entradas de cables de control e instrumentación en gabinetes eléctricos."),
        ("073031201", "Prensaestopa Antipolvo Kellems® 073031201 1/2\" NPT (0.32\"-0.43\") Hubbell",
         "Kellems® Strain Relief Grips", "Conector antipolvo de alivio de tensión 1/2\" NPT para cables aislados de 8.1 a 10.9 mm.",
         {"Rosca": "1/2\" NPT", "RangoCable": "0.32\" a 0.43\" (8.1 a 10.9 mm)", "LongitudMalla": "3.75\" (9.52 cm)"},
         "Cajas de control, sensores y tableros industriales."),
        ("073031202", "Prensaestopa Antipolvo Kellems® 073031202 1/2\" NPT (0.43\"-0.54\") Hubbell",
         "Kellems® Strain Relief Grips", "Conector antipolvo de alivio de tensión 1/2\" NPT para cables de 10.9 a 13.7 mm.",
         {"Rosca": "1/2\" NPT", "RangoCable": "0.43\" a 0.54\" (10.9 a 13.7 mm)", "LongitudMalla": "4.75\" (12.06 cm)"},
         "Conexiones de fuerza y mando en planta industrial."),
        ("073031203A", "Prensaestopa Antipolvo Kellems® 073031203A 3/4\" NPT (0.54\"-0.73\") Hubbell",
         "Kellems® Strain Relief Grips", "Conector de alivio de tensión antipolvo 3/4\" NPT con malla galvanizada para cables de 13.7 a 18.5 mm.",
         {"Rosca": "3/4\" NPT", "RangoCable": "0.54\" a 0.73\" (13.7 a 18.5 mm)", "LongitudMalla": "6.5\" (16.51 cm)"},
         "Alimentadores flexibles en equipos móviles, grúas y tableros."),
        ("073031204", "Prensaestopa Antipolvo Kellems® 073031204 1\" NPT (0.73\"-0.97\") Hubbell",
         "Kellems® Strain Relief Grips", "Conector de alivio de tensión antipolvo 1\" NPT para cables de potencia de 18.5 a 24.6 mm.",
         {"Rosca": "1\" NPT", "RangoCable": "0.73\" a 0.97\" (18.5 a 24.6 mm)", "LongitudMalla": "7\" (17.78 cm)"},
         "Conexión de motores trifásicos y máquinas industriales de potencia media."),
        ("073031205", "Prensaestopa Antipolvo Kellems® 073031205 1-1/4\" NPT (0.97\"-1.25\") Hubbell",
         "Kellems® Strain Relief Grips", "Conector de alivio de tensión antipolvo 1-1/4\" NPT para cables gruesos de 24.6 a 31.7 mm.",
         {"Rosca": "1-1/4\" NPT", "RangoCable": "0.97\" a 1.25\" (24.6 a 31.7 mm)", "LongitudMalla": "9\" (22.86 cm)"},
         "Acometidas pesadas flexibles en maquinaria minera e industrial.")
    ]
    for code, name, series, desc, specs, app in kellems:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Instalaciones Eléctricas y Conectividad",
            "Family": "Mallas Sujetacables y Prensaestopas (Kellems)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # =========================================================================
    # E. CONECTORES DE DISTRIBUCIÓN AÉREA, HERRAJES, TIERRA Y HERRAMIENTAS (DA.pdf)
    # =========================================================================

    # E.1 Retenciones y Remates Aéreos (Overhead Deadends - Sección DA)
    deadends = [
        ("GD110", "Retención Automática para Cobre GD110 (#8 Sólido) Fargo® Hubbell",
         "Fargo® GD100 Cobre", "Remate o grapa de retención automática para conductor de cobre sólido #8 (3.1-3.3 mm).",
         {"Conductor": "Cobre Sólido #8 AWG", "RangoDiametro": "0.12\" a 0.13\" (3.1 a 3.3 mm)", "TipoAsa": "Flex Bail"},
         "Remate de acometidas y líneas aéreas secundarias en cobre."),
        ("GD511", "Retención Automática Clevis para Cobre GD511 (#6 Sólido) Fargo® Hubbell",
         "Fargo® GD500 Cobre", "Retención automática plena tensión con asa tipo horquilla (Clevis Bail) para cobre #6 sólido.",
         {"Conductor": "Cobre Sólido #6 AWG", "RangoDiametro": "0.16\" a 0.17\" (4.0 a 4.4 mm)", "TipoAsa": "Clevis Bail acero galvanizado"},
         "Remate primario aéreo en postes de distribución eléctrica."),
        ("GD512", "Retención Automática Clevis para Cobre GD512 (#4 Sólido / #6 Trenzado) Fargo® Hubbell",
         "Fargo® GD500 Cobre", "Retención automática con horquilla Clevis para cobre sólido #4 o trenzado equivalente.",
         {"Conductor": "Cobre #4 Sólido / 8A Copperweld", "RangoDiametro": "0.19\" a 0.20\" (4.9 a 5.2 mm)", "TipoAsa": "Clevis Bail"},
         "Líneas aéreas de distribución en cobre."),
        ("GD111Z", "Retención Automática Asa Z Inoxidable GD111Z (#6 Cobre) Fargo® Hubbell",
         "Fargo® GD100 Cobre", "Retención automática para cobre #6 equipada con asa rígida tipo Z de acero inoxidable.",
         {"Conductor": "Cobre Sólido #6 AWG", "RangoDiametro": "4.0 a 4.4 mm", "TipoAsa": "Z Bail acero inoxidable"},
         "Remate rápido en aisladores de espiga o carrete."),
        ("GD4442A", "Retención Automática Aluminio Clevis GD4442A (#4 a #2 ACSR/AAAC/AAC) Fargo® Hubbell",
         "Fargo® GD400 Aluminio", "Retención automática plena tensión (ANSI C119.4 Clase A, 95% de resistencia del cable) para conductores ACSR, AAAC y AAC #4 a #2 con embudo rojo-naranja e inhibidor.",
         {"Conductores": "#4 a #2 (6/1) ACSR, AAAC, AAC", "RangoDiametro": "0.220\" a 0.320\" (5.59 a 8.13 mm)", "TipoAsa": "Clevis Bail", "CodigoColor": "Rojo-Naranja", "Norma": "ANSI C119.4 Clase A Full Tension"},
         "Remate rápido de líneas aéreas primarias y secundarias de distribución en aluminio."),
        ("GD4042AZ", "Retención Automática Aluminio Asa Z GD4042AZ (#4 a #2 ACSR/AAC) Fargo® Hubbell",
         "Fargo® GD400 Aluminio", "Retención automática de aluminio #4 a #2 con asa tipo Z de acero inoxidable para aplicaciones primarias.",
         {"Conductores": "#4 a #2 ACSR, AAAC, AAC", "RangoDiametro": "5.59 a 8.13 mm", "TipoAsa": "SS Z Bail", "CodigoColor": "Rojo-Naranja"},
         "Remates aéreos de distribución eléctrica."),
        ("GD4042A", "Retención Automática Aluminio Asa Flexible GD4042A (#4 a #2 ACSR/AAC) Fargo® Hubbell",
         "Fargo® GD400 Aluminio", "Retención automática con asa trenzada flexible de acero inoxidable para acometidas y redes secundarias.",
         {"Conductores": "#4 a #2 ACSR, AAAC, AAC", "RangoDiametro": "5.59 a 8.13 mm", "TipoAsa": "SS Flex Bail", "CodigoColor": "Rojo-Naranja"},
         "Acometidas aéreas secundarias y retenciones en redes de baja tensión."),
        ("SW7195LB", "Tensor de Cuña para Acometida Asa Rígida SW7195LB (#6 a #2 ACSR) Fargo® Hubbell",
         "Fargo® Service Wedge", "Tensor de cuña (Service Wedge) de aleación de aluminio con asa rígida de acero inoxidable y seguro de cierre para neutro portante en acometidas.",
         {"Conductores": "#6 a #2 ACSR/AAAC, #6 a #1 AAC", "RangoDiametro": "0.184\" a 0.332\" (4.7 a 8.4 mm)", "CargaRuptura": "1,000 lbs (4.45 kN)", "CodigoColor": "Naranja", "TipoAsa": "Rígida Inoxidable (LB)"},
         "Anclaje y ajuste de flecha en acometidas aéreas tríplex/cuádruplex sobre neutro desnudo."),
        ("SW7195FL", "Tensor de Cuña para Acometida Asa Flexible SW7195FL (#6 a #2 ACSR) Fargo® Hubbell",
         "Fargo® Service Wedge", "Tensor de cuña para acometida equipado con asa flexible trenzada recubierta para ganchos pequeños.",
         {"Conductores": "#6 a #2 ACSR/AAAC", "RangoDiametro": "4.7 a 8.4 mm", "CargaRuptura": "1,000 lbs (4.45 kN)", "TipoAsa": "Flexible recubierta (FL)"},
         "Remate de acometidas aéreas en fachadas y postes."),
        ("ASOD3981N", "Grapa de Retención Empernada Apertura Lateral ASOD3981N (#6 a 2/0 ACSR) Anderson® Hubbell",
         "Anderson® ASOD", "Grapa de retención en aleación de aluminio de apertura lateral con 1 perno en U de 3/8\" para instalación sin desarmar el herraje.",
         {"Conductores": "#6 (6/1) a 2/0 (6/1) ACSR / #4 a 2/0 AAC", "RangoDiametro": "0.19\" a 0.48\" (5 a 12 mm)", "PernosU": "1 x 3/8\"", "ResistenciaUltima": "6,000 lbs (26.69 kN)"},
         "Retención terminal y ángulos mayores en líneas aéreas de media tensión."),
        ("ADSO46N", "Grapa de Retención Empernada Apertura Lateral ADSO46N (#6 a 2/0 ACSR) Anderson® Hubbell",
         "Anderson® ADSO", "Grapa de remate de cuerpo robusto (7,000 lbs) en aluminio con apertura lateral y perno U de 3/8\".",
         {"Conductores": "#6 a 2/0 ACSR / #4 a 3/0 AAC", "RangoDiametro": "4.57 a 11.68 mm", "ResistenciaUltima": "7,000 lbs (31.14 kN)"},
         "Remates de líneas aéreas primarias en crucetas y postes."),
        ("TTSB416671", "Ménsula de Suspensión Tangente para Cable Tríplex TTSB416671 (#2 ACSR-477 MCM) Anderson® Hubbell",
         "Anderson® TTSB", "Soporte de suspensión tangente en aleación de aluminio para conductor tríplex/cuádruplex, montaje en poste con perno pasante de 5/8\".",
         {"Conductores": "#2 ACSR a 477 MCM AAC", "AnguloGiroMax": "15°", "Material": "Aleación de aluminio"},
         "Suspensión intermedia de redes secundarias preensambladas en poste o fachada.")
    ]
    for code, name, series, desc, specs, app in deadends:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Retenciones y Remates Aéreos (Deadends)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # E.2 Empalmes Aéreos y de Compresión (Splices - Sección DB)
    splices = [
        ("GLSF402A", "Empalme Automático SureFit™ Aluminio GLSF402A (#4 ACSR/AAC) Fargo® Hubbell",
         "Fargo® SureFit GLSF", "Empalme automático plena tensión (ANSI C119.4 Clase A) con guías desplegables codificadas en color naranja e inhibidor de fábrica.",
         {"Conductores": "#4 ACSR, AAAC, AAC", "RangoDiametro": "0.225\" a 0.250\" (5.71 a 6.35 mm)", "CodigoColor": "Naranja", "Longitud": "10\" (254 mm)", "Norma": "ANSI C119.4 Clase A"},
         "Unión rápida plena tensión en líneas aéreas de aluminio #4 AWG."),
        ("GLSF4042A", "Empalme Automático SureFit™ Aluminio GLSF4042A (#4 a #2 ACSR/AAC) Fargo® Hubbell",
         "Fargo® SureFit GLSF", "Empalme automático plena tensión con embudos guías desplegables para conductores #4 a #2.",
         {"Conductores": "#4 a #2 (6/1) ACSR, AAAC, AAC", "RangoDiametro": "0.220\" a 0.320\" (5.59 a 8.13 mm)", "CodigoColor": "Rojo-Naranja", "Longitud": "13\" (330 mm)"},
         "Reparación y tendido de vanos en líneas aéreas de distribución."),
        ("GLSF406A", "Empalme Automático SureFit™ Aluminio GLSF406A (1/0 ACSR/AAC) Fargo® Hubbell",
         "Fargo® SureFit GLSF", "Empalme automático plena tensión para conductor 1/0 ACSR, AAAC o AAC.",
         {"Conductores": "1/0 ACSR, AAAC, AAC", "RangoDiametro": "0.355\" a 0.400\" (9.0 a 10.16 mm)", "Norma": "ANSI C119.4 Clase A"},
         "Empalme aéreo de alimentadores primarios 1/0 AWG."),
        ("GL401", "Empalme Automático Aluminio GL401 (#6 a #4 ACSR/AAC) Fargo® Hubbell",
         "Fargo® GL400", "Empalme automático de aluminio con mordazas inhibidas y guías de color azul para calibres #6 a #4.",
         {"Conductores": "#6 a #4 ACSR, AAAC, AAC", "RangoDiametro": "0.184\" a 0.263\" (4.68 a 6.70 mm)", "CodigoColor": "Azul", "Longitud": "14\" (356 mm)"},
         "Unión rápida de líneas aéreas en distribución eléctrica."),
        ("GL402A", "Empalme Automático Aluminio GL402A (#4 ACSR/AAC) Fargo® Hubbell",
         "Fargo® GL400", "Empalme automático plena tensión de aluminio para conductor #4 con embudo naranja.",
         {"Conductores": "#4 ACSR, AAAC, AAC", "RangoDiametro": "5.72 a 6.35 mm", "CodigoColor": "Naranja", "Longitud": "9\" (230 mm)"},
         "Tendido y reparación de redes aéreas #4."),
        ("GL404A", "Empalme Automático Aluminio GL404A (#2 ACSR/AAC) Fargo® Hubbell",
         "Fargo® GL400", "Empalme automático plena tensión de aluminio para conductor #2 ACSR/AAAC/AAC.",
         {"Conductores": "#2 (6/1) ACSR, AAAC, AAC", "RangoDiametro": "0.280\" a 0.320\" (7.11 a 8.13 mm)"},
         "Empalme de líneas aéreas de aluminio calibre #2 AWG."),
        ("GL110", "Empalme Automático Cobre GL110 (#8 Sólido) Fargo® Hubbell",
         "Fargo® GL100 Cobre", "Empalme automático en tubo de cobre estirado y mordazas de bronce con inhibidor para cobre #8 sólido.",
         {"Conductor": "Cobre Sólido #8 AWG", "RangoDiametro": "0.12\" a 0.13\" (3.1 a 3.3 mm)", "Norma": "ANSI C119.4 Clase 1A"},
         "Empalme rápido de líneas aéreas de cobre #8."),
        ("GL111", "Empalme Automático Cobre GL111 (#6 Sólido) Fargo® Hubbell",
         "Fargo® GL100 Cobre", "Empalme automático para conductor de cobre sólido #6 AWG.",
         {"Conductor": "Cobre Sólido #6 AWG", "RangoDiametro": "0.16\" a 0.17\" (4.0 a 4.4 mm)"},
         "Reparación y empalme de redes aéreas en cobre #6."),
        ("GL112", "Empalme Automático Cobre GL112 (#4 Sólido / 8A Copperweld) Fargo® Hubbell",
         "Fargo® GL100 Cobre", "Empalme automático para conductor de cobre #4 sólido.",
         {"Conductor": "Cobre Sólido #4 AWG", "RangoDiametro": "0.19\" a 0.20\" (4.9 a 5.2 mm)"},
         "Líneas aéreas secundarias y primarias de cobre #4."),
        ("VAUS66", "Empalme Reductor por Compresión Versa-Crimp® VAUS66 (#8-#4 Al/Cu a #6 ACSR) Anderson® Hubbell",
         "Anderson® Versa-Crimp®", "Manga de empalme por compresión de tensión mínima compatible con herramientas sin dados Versa-Crimp VC6 y dados convencionales.",
         {"RangoPrincipal": "#8 Str. a #4 Sol. Al/Cu y #6 ACSR", "Herramienta": "Versa-Crimp VC6 / Burndy BG", "CodigoColor": "Azul"},
         "Derivaciones y empalmes bimetálicos de bajantes o acometidas."),
        ("VAUS48", "Empalme Reductor por Compresión Versa-Crimp® VAUS48 (#8-#2 Al/Cu a #8-#6 Cu) Anderson® Hubbell",
         "Anderson® Versa-Crimp®", "Empalme reductor de aluminio bimetálico para transición de conductor aluminio/ACSR a cobre.",
         {"LadoA": "#8 Str. a #2 Sol. Al/Cu y #6-#4 ACSR", "LadoB": "#8 Str. Al y #8 Str.-#6 Sol. Cu", "CodigoColor": "Naranja / Verde"},
         "Transición aluminio-cobre en acometidas aéreas sin par galvánico."),
        ("VAUS46", "Empalme Reductor por Compresión Versa-Crimp® VAUS46 (#8-#2 Al/Cu) Anderson® Hubbell",
         "Anderson® Versa-Crimp®", "Empalme de compresión reductor compatible con sistema Versa-Crimp VC6.",
         {"RangoPrincipal": "#8 Str. a #2 Sol. Al/Cu y #6-#4 ACSR", "Herramienta": "Versa-Crimp VC6"},
         "Empalmes de reducción en redes secundarias de distribución.")
    ]
    for code, name, series, desc, specs, app in splices:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Empalmes Aéreos y de Compresión (Splices)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # E.3 Grapas de Línea Viva, Estribos y Conectores Generales (Secciones DC y DD)
    clamps = [
        ("S1520AA", "Grapa de Línea Viva Aluminio S1520AA (#8 a 1/0 ACSR) Fargo® Hubbell",
         "Fargo® S1500A", "Grapa de derivación para línea energizada (Hot Line Tap Clamp) en aleación de aluminio con perno de ojo en bronce estañado operable con pértiga.",
         {"Principal": "#8 a 1/0 ACSR / #6 a 2/0 AAC", "Derivacion": "#8 a 1/0 ACSR / #8 a 2/0 Cu-AAC", "Material": "Aleación de aluminio / Perno ojo bronce estañado", "Operacion": "Pértiga estándar (Hot Stick)"},
         "Derivaciones energizadas hacia transformadores, cortacircuitos y pararrayos."),
        ("GA106L", "Conector de Línea Viva Aluminio Engrasado GA106L (3/0-397.5 ACSR) Anderson® Hubbell",
         "Anderson® GA100", "Conector robusto de línea viva en aluminio con resorte Belleville inoxidable y grasa inhibidora Fargolene para conexiones aluminio-aluminio o bimetálicas.",
         {"Principal": "3/0 a 397.5 MCM ACSR / 4/0 a 477 MCM AAC", "Derivacion": "#6 a 4/0 ACSR / #6 a 266.8 AAC-Cu", "Caracteristica": "Engrasado y embolsado de fábrica (Sufijo L)"},
         "Conexiones principales de alta corriente en líneas energizadas y subestaciones."),
        ("BC20", "Grapa de Línea Viva Bronce BC20 (#8 a 2/0 Cu) Anderson® Hubbell",
         "Anderson® BC20", "Grapa de derivación para línea viva en aleación de latón/bronce diseñada para conductores de cobre #8 a 2/0 AWG.",
         {"Principal": "#8 a 2/0 AWG Cobre", "Derivacion": "#8 a 2/0 AWG Cobre", "Material": "Latón / Perno ojo bronce", "Angulo": "15°"},
         "Derivaciones cobre-cobre con pértiga en líneas aéreas energizadas."),
        ("BC20LD", "Grapa de Línea Viva Bronce Pico Largo BC20LD (#8 a 2/0 Cu) Anderson® Hubbell",
         "Anderson® BC20", "Grapa de línea viva en bronce con extensión tipo pico de pato (Duckbill) para acople más fácil a estribos o conductores.",
         {"Principal": "#8 a 2/0 AWG Cobre", "Derivacion": "#8 a 2/0 AWG Cobre", "Caracteristica": "Pico largo (Long Duckbill)"},
         "Mantenimiento con línea energizada y acople sobre estribos."),
        ("AHLS022016E", "Grapa con Estribo de Cobre AHLS022016E (#8 a 2/0 ACSR/AAC) Anderson® Hubbell",
         "Anderson® AHLS", "Grapa de aluminio con estribo de cobre #4 AWG inclinado a 30° para proteger el conductor principal contra el arco al operar grapas de línea viva.",
         {"ConductorPrincipal": "#8 a 2/0 ACSR/AAC", "Estribo": "Cobre #4 AWG (0.204\")", "PernoOjo": "3/8\" bronce estañado a 30°"},
         "Puntos de derivación frecuente con pértiga sobre líneas de aluminio evitando daño al cable."),
        ("GA9404", "Conector de Ranura Paralela Aluminio Un Perno GA9404 (#4 a 4/0 ACSR) Anderson® Hubbell",
         "Anderson® GA9000", "Conector tipo prensa (vise-type) de un perno con separador bimetálico de aluminio y arandela de neopreno para uniones Al-Al o Al-Cu.",
         {"Principal": "#4 a 4/0 ACSR / AAC", "Derivacion": "#12 Sol. a #10 Sol. o equivalente", "Perno": "3/8\" aluminio", "Norma": "ANSI C119.4"},
         "Empalmes en puente, acometidas aéreas y derivaciones secundarias."),
        ("GA9520", "Conector de Ranura Paralela Aluminio Dos Pernos GA9520 (4/0 a 477 MCM ACSR) Anderson® Hubbell",
         "Anderson® GA9000", "Conector tipo prensa de rango extendido con dos pernos de 1/2\" para conductores gruesos hasta 477 MCM ACSR / 600 MCM AAC.",
         {"Principal": "4/0 a 477 MCM ACSR / 4/0 a 600 MCM AAC", "Derivacion": "4/0 a 477 MCM ACSR", "Pernos": "2 x 1/2\""},
         "Puentes de media tensión y derivaciones en troncales primarias de aluminio."),
        ("GC8002GL", "Conector de Ranura Paralela Bronce GC8002GL (#8 Sol. a #2 Sol. Cu) Anderson® Hubbell",
         "Anderson® GC8000", "Conector tipo prensa de bronce para conexiones cobre-cobre con empaque e inhibidor de fábrica (GL).",
         {"RangoConductor": "#8 Sol. a #2 Sol. Cobre", "Perno": "5/16\"", "Caracteristica": "Engrasado e inhibido (GL)"},
         "Empalmes de cobre, remates de lazo y derivaciones de acometida."),
        ("GC8010GL", "Conector de Ranura Paralela Bronce GC8010GL (#8 Sol. a 1/0 Sol. Cu) Anderson® Hubbell",
         "Anderson® GC8000", "Conector tipo prensa en aleación de cobre con inhibidor de fábrica hasta 1/0 AWG.",
         {"RangoConductor": "#8 Sol. a 1/0 Sol. Cobre", "Perno": "5/16\"", "Caracteristica": "Engrasado (GL)"},
         "Derivaciones y puentes en redes aéreas de cobre."),
        # GC5000 aparece en DD-7 y DH-3: se consolida aquí como código GC5006 y GC5008SH + nota de serie GC5000
        ("GC5008SH", "Conector Partido / Prensa Un Perno Bronce GC5008SH (#11 Sol. a #8 Str. Cu) Anderson® Hubbell",
         "Anderson® GC5000", "Conector compacto de un solo perno con cabeza hexagonal ranurada en bronce para empalmes y puesta a tierra en cobre.",
         {"RangoConductor": "#11 Sol. a #8 Str. Cobre", "Perno": "1/4\" ranurado", "Material": "Aleación de cobre / Acero inoxidable"},
         "Conexiones de cobre en acometidas y derivaciones de puesta a tierra."),
        ("GC5006", "Conector Tipo Prensa Un Perno Bronce GC5006 (#10 Sol. a #6 Sol. Cu) Anderson® Hubbell",
         "Anderson® GC5000", "Conector monoperno de aleación de cobre serie GC5000 para empalmes, derivaciones de acometida y conexiones a tierra Cu-Cu (Secciones DD y DH).",
         {"RangoConductor": "#10 Sol. a #6 Sol. Cobre", "Material": "Aleación de cobre", "Certificacion": "RUS Listed"},
         "Empalmes de acometida y puesta a tierra en cobre de alta presión con bajo torque.")
    ]
    for code, name, series, desc, specs, app in clamps:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Grapas de Línea Viva y Conectores de Distribución",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # E.4 Herrajes Preformados (Formed Wire - Sección DE)
    formed_wire = [
        ("FWDE1102", "Retención Preformada para Cable de Retenida FWDE1102 (3/16\" Acero Galv.) Fargo® Hubbell",
         "Fargo® FWDE", "Remate preformado de acero extra alta resistencia (EHS) galvanizado Clase B para cable de retenida de 3/16\", sostiene 100% de la carga de ruptura.",
         {"TamanoNominal": "3/16\" (4.41 a 5.16 mm)", "CargaMaxima": "3,990 lbs (17.7 kN)", "Longitud": "20\" (508 mm)", "CodigoColor": "Rojo", "Material": "Acero EHS Galvanizado ASTM A641"},
         "Anclaje de cables de retenida (vientos) en postes de distribución eléctrica."),
        ("FWDE1103", "Retención Preformada para Cable de Retenida FWDE1103 (7/32\" Acero Galv.) Fargo® Hubbell",
         "Fargo® FWDE", "Remate preformado de acero EHS galvanizado para cable de retenida de 7/32\".",
         {"TamanoNominal": "7/32\" (5.18 a 5.84 mm)", "CargaMaxima": "5,400 lbs (24.0 kN)", "Longitud": "24\" (610 mm)", "CodigoColor": "Verde"},
         "Sujeción mecánica de retenidas en estructuras aéreas."),
        ("FWDE1104", "Retención Preformada para Cable de Retenida FWDE1104 (1/4\" Acero Galv.) Fargo® Hubbell",
         "Fargo® FWDE", "Remate preformado para cable de acero galvanizado de 1/4\", listado RUS.",
         {"TamanoNominal": "1/4\" (5.87 mm+)", "CargaMaxima": "6,650 lbs (29.6 kN)", "CodigoColor": "Amarillo", "Certificacion": "RUS Listed"},
         "Retenidas estándar de 1/4\" en líneas aéreas de media tensión."),
        ("BDE9102", "Retención Preformada Bezinal® para Retenida BDE9102 (3/16\") Fargo® Hubbell",
         "Fargo® BDE Bezinal", "Remate preformado con recubrimiento aleación Zinc-Aluminio Bezinal® (ASTM A855) para alta resistencia a corrosión costera.",
         {"TamanoNominal": "3/16\" (4.41 a 5.16 mm)", "CargaMaxima": "3,990 lbs (17.7 kN)", "Recubrimiento": "Bezinal® Zinc-Aluminio ASTM A855", "CodigoColor": "Rojo"},
         "Retenidas en zonas salinas, costeras o de alta contaminación industrial."),
        ("BDE9104", "Retención Preformada Bezinal® para Retenida BDE9104 (1/4\") Fargo® Hubbell",
         "Fargo® BDE Bezinal", "Remate preformado Bezinal® de 1/4\" contra corrosión severa.",
         {"TamanoNominal": "1/4\"", "CargaMaxima": "6,650 lbs (29.6 kN)", "Recubrimiento": "Bezinal® ASTM A855"},
         "Anclaje de postes en ambientes marinos e industriales."),
        ("AWDE4108", "Retención Preformada Alumoweld® AWDE4108 (4M / 3#10) Fargo® Hubbell",
         "Fargo® AWDE", "Remate preformado de acero recubierto de aluminio Alumoweld® conforme a ASTM B415.",
         {"TamanoNominal": "4M, 3#10 Alumoweld®", "Norma": "ASTM B415"},
         "Cables de retenida y cables de guarda Alumoweld® en subestaciones y líneas."),
        ("FWLS2102", "Empalme Preformado para Cable de Retenida FWLS2102 (3/16\") Fargo® Hubbell",
         "Fargo® FWLS", "Empalme helicoidal preformado de 2 subconjuntos para reparar cable mensajero o retenida de 3/16\" manteniendo 100% de la resistencia.",
         {"TamanoNominal": "3/16\" (4.41 a 5.16 mm)", "CargaMaxima": "3,990 lbs (17.7 kN)", "Longitud": "27\" (685 mm)", "CodigoColor": "Rojo"},
         "Reparación en sitio de cables mensajeros o retenidas dañadas."),
        ("FWLS2103", "Empalme Preformado para Cable de Retenida FWLS2103 (7/32\") Fargo® Hubbell",
         "Fargo® FWLS", "Empalme helicoidal preformado para cable de acero de 7/32\".",
         {"TamanoNominal": "7/32\" (5.18 a 5.84 mm)", "CargaMaxima": "5,400 lbs (24.0 kN)", "Longitud": "29\" (737 mm)", "CodigoColor": "Verde"},
         "Unión y reparación de retenidas de 7/32\"."),
        ("FWLS2104", "Empalme Preformado para Cable de Retenida FWLS2104 (1/4\") Fargo® Hubbell",
         "Fargo® FWLS", "Empalme helicoidal preformado para cable de acero galvanizado de 1/4\".",
         {"TamanoNominal": "1/4\"", "CargaMaxima": "6,650 lbs (29.6 kN)"},
         "Reparación rápida de retenidas de 1/4\" en campo."),
        ("DGFW4554", "Retención Preformada de Distribución DGFW4554 (#6 ACSR/AAC) Fargo® Hubbell",
         "Fargo® Distribution Grip", "Remate preformado de aleación de aluminio para sujeción directa de conductor eléctrico #6 ACSR/AAC sobre aislador carrete o espiga.",
         {"Conductor": "#6 (6/1) ACSR / #6 (7W) AAC-AAAC", "RangoDiametro": "0.182\" a 0.203\" (4.62 a 5.15 mm)", "Longitud": "16\" (406 mm)", "CodigoColor": "Azul"},
         "Remates de distribución aérea secundaria y primaria ligera."),
        ("DGFW4541", "Retención Preformada de Distribución DGFW4541 (#4 ACSR/AAC) Fargo® Hubbell",
         "Fargo® Distribution Grip", "Remate preformado de distribución para conductor #4 ACSR, AAC o AAAC.",
         {"Conductor": "#4 (6/1) ACSR / #4 (7W) AAC-AAAC", "RangoDiametro": "0.229\" a 0.257\" (5.81 a 6.53 mm)"},
         "Remate de conductores #4 AWG en redes aéreas de distribución.")
    ]
    for code, name, series, desc, specs, app in formed_wire:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Herrajes Preformados (Formed Wire)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # E.5 Terminales de Compresión (Sección DF)
    lugs = [
        ("VACL214", "Terminal de Compresión Bimetálico 1 Agujero VACL214 (#2 Al/Cu, Perno 1/4\") Anderson® Hubbell",
         "Anderson® VERSAtile™", "Terminal de compresión en aleación de aluminio estañado prellenado con inhibidor, apto para conductores de aluminio o cobre y herramientas Versa-Crimp o convencionales.",
         {"Conductor": "#2 Str. Al/Cu (rango #6 a #2)", "AgujerosPala": "1 agujero (perno 1/4\")", "Calificacion": "AL9CU (90°C) UL Listed", "Longitud": "2-1/2\" (63.5 mm)"},
         "Conexión de cables de aluminio o cobre a barras, interruptores y transformadores."),
        ("VACL4012", "Terminal de Compresión Bimetálico 1 Agujero VACL4012 (4/0 Al/Cu, Perno 1/2\") Anderson® Hubbell",
         "Anderson® VERSAtile™", "Terminal de compresión bimetálico para 4/0 AWG aluminio o cobre con pala de 1/2\".",
         {"Conductor": "4/0 Str. Al/Cu (rango #2 a 4/0)", "AgujerosPala": "1 agujero (perno 1/2\")", "Calificacion": "AL9CU (90°C) UL Listed", "Longitud": "3-1/2\" (88.9 mm)"},
         "Acometidas de tableros generales, interruptores principales y transformadores."),
        ("VCEL02114S1", "Terminal de Compresión Compacto VCEL02114S1 (1/0 Al/Cu, Perno 1/4\") Anderson® Hubbell",
         "Anderson® VCEL", "Terminal compacto de compresión para reemplazo directo de zapatas mecánicas en equipos eléctricos hasta 1/0 AWG.",
         {"Conductor": "1/0 Str. Al/Cu (rango #8 a 1/0)", "AgujerosPala": "1 agujero (perno 1/4\")", "Calificacion": "AL9CU (90°C)"},
         "Terminación dentro de interruptores caja moldeada (breakers) con espacio reducido."),
        ("VCEL021516H1", "Terminal de Compresión Compacto VCEL021516H1 (1/0 Al/Cu, Perno 5/16\") Anderson® Hubbell",
         "Anderson® VCEL", "Terminal compacto de compresión para 1/0 Al/Cu con perforación para perno de 5/16\".",
         {"Conductor": "1/0 Str. Al/Cu", "AgujerosPala": "1 agujero (perno 5/16\")", "Calificacion": "AL9CU"},
         "Equipos eléctricos y tableros con bornes de 5/16\"."),
        ("VCEL02138H1", "Terminal de Compresión Compacto VCEL02138H1 (1/0 Al/Cu, Perno 3/8\") Anderson® Hubbell",
         "Anderson® VCEL", "Terminal compacto bimetálico para cable 1/0 AWG y perno de 3/8\".",
         {"Conductor": "1/0 Str. Al/Cu", "AgujerosPala": "1 agujero (perno 3/8\")", "Calificacion": "AL9CU"},
         "Conexiones a barrajes y contactores de potencia."),
        ("VHCL10516", "Terminal de Compresión Cobre Caño Largo VHCL10516 (1/0 Cu, Perno 5/16\") Anderson® Hubbell",
         "Anderson® VHCL Cobre", "Terminal de compresión de cobre puro caño estándar/largo codificado en color rosa para calibre 1/0 AWG cobre.",
         {"Conductor": "1/0 Str. Cobre únicamente (rango #6 a 1/0)", "AgujerosPala": "1 agujero (perno 5/16\")", "CodigoColor": "Rosa"},
         "Acometidas de cobre en subestaciones, CCM y tableros principales."),
        ("VCELC03038H1", "Terminal de Compresión Cobre VCELC03038H1 (3/0 Cu, Perno 3/8\") Anderson® Hubbell",
         "Anderson® VCELC Cobre", "Terminal de compresión en cobre compatible con ponchado Versa-Crimp (VC7) o dados convencionales para cable 3/0 AWG.",
         {"Conductor": "3/0 Str. Cobre", "AgujerosPala": "1 agujero (perno 3/8\")", "Herramienta": "VC7 / Convencional"},
         "Conexiones de potencia en cobre en tableros y transformadores."),
        ("VCELC05012H1", "Terminal de Compresión Cobre VCELC05012H1 (250 MCM / 4/0 Flex Cu, Perno 1/2\") Anderson® Hubbell",
         "Anderson® VCELC Cobre", "Terminal de compresión en cobre para conductores de potencia 250 MCM o cable de soldadura 1/0-2/0.",
         {"Conductor": "250 MCM Cobre", "AgujerosPala": "1 agujero (perno 1/2\")", "Herramienta": "VC7 / Convencional"},
         "Alimentadores principales de cobre en baja tensión."),
        ("VCELC07512H1", "Terminal de Compresión Cobre VCELC07512H1 (350-500 MCM Cu, Perno 1/2\") Anderson® Hubbell",
         "Anderson® VCELC Cobre", "Terminal de compresión de cobre de gran calibre para barras de subestación con perno de 1/2\".",
         {"Conductor": "350 a 500 MCM Cobre (cable flex 3/0-4/0)", "AgujerosPala": "1 agujero (perno 1/2\")"},
         "Salidas de transformadores y tableros generales de alta corriente.")
    ]
    for code, name, series, desc, specs, app in lugs:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Conectividad y Borneras",
            "Family": "Terminales de Compresión (Lugs)",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # E.6 Puesta a Tierra y Compuestos Eléctricos (Secciones DH y DI)
    grounding = [
        ("GC4G4", "Conector de Puesta a Tierra Bronce Cable a Varilla 1/2\" GC4G4 (#8 Sol.-#4 Str. Cu) Anderson® Hubbell",
         "Anderson® GC Tierra", "Grapa de bronce de alta resistencia apta para enterramiento directo (Direct Burial) para unir conductor de cobre a varilla de puesta a tierra de 1/2\" (0.500\").",
         {"DiametroVarilla": "1/2\" (0.500\" / 12.7 mm)", "RangoCableCu": "#8 Sol. a #4 Str. Cobre", "Material": "Bronce / Tornillería bronce silicio o inox", "AptoEnterramiento": "Sí (Direct Burial)"},
         "Sistemas de puesta a tierra en subestaciones, postes y edificios."),
        ("GC5G5", "Conector de Puesta a Tierra Bronce Cable a Varilla 5/8\" GC5G5 (#10 Sol.-#2 Str. Cu) Anderson® Hubbell",
         "Anderson® GC Tierra", "Grapa de bronce para varilla Copperweld estándar de 5/8\" (0.625\") apta para enterramiento directo.",
         {"DiametroVarilla": "5/8\" (0.625\" / 15.88 mm)", "RangoCableCu": "#10 Sol. a #2 Str. Cobre", "Material": "Bronce", "AptoEnterramiento": "Sí (Direct Burial)"},
         "Mallas de puesta a tierra y electrodos Copperweld de 5/8\"."),
        ("GC6G6", "Conector de Puesta a Tierra Bronce Cable a Varilla 3/4\" GC6G6 (#8 Sol.-#2 Sol. Cu) Anderson® Hubbell",
         "Anderson® GC Tierra", "Grapa de bronce robusta para varilla o tubo de tierra de 3/4\" (0.750\").",
         {"DiametroVarilla": "3/4\" (0.750\" / 19.05 mm)", "RangoCableCu": "#8 Sol. a #2 Sol. Cobre", "AptoEnterramiento": "Sí"},
         "Puesta a tierra industrial y pararrayos en electrodos de 3/4\"."),
        ("GC207", "Perno de Puesta a Tierra Tipo Prensa Bronce GC207 (#6 Sol. a 1/0 Str. Cu) Anderson® Hubbell",
         "Anderson® GC200", "Perno de tierra resistente a vibraciones con espárrago roscado 1/2\"-13 y ranura en V para fijación a estructuras metálicas o tanques de transformador.",
         {"RangoCableCu": "#6 Sol. a 1/0 Str. Cobre", "RoscaEsparrago": "1/2\"-13", "Material": "Aleación de cobre / Acero inoxidable"},
         "Aterrizamiento de estructuras metálicas, racks y tanques de transformadores."),
        ("GC208", "Perno de Puesta a Tierra Tipo Prensa Bronce GC208 (#4 Str. a 2/0 Str. Cu) Anderson® Hubbell",
         "Anderson® GC200", "Perno de puesta a tierra en bronce con espárrago 1/2\"-13 para cables hasta 2/0 AWG.",
         {"RangoCableCu": "#4 Str. a 2/0 Str. Cobre", "RoscaEsparrago": "1/2\"-13"},
         "Aterrizamiento de equipos de subestación y barrajes."),
        ("GC209", "Perno de Puesta a Tierra Tipo Prensa Bronce GC209 (#3 Sol. a 4/0 Str. Cu) Anderson® Hubbell",
         "Anderson® GC200", "Perno de tierra de alta capacidad hasta 4/0 AWG con contratuerca de bronce incluida.",
         {"RangoCableCu": "#3 Sol. a 4/0 Str. Cobre", "RoscaEsparrago": "1/2\"-13"},
         "Mallas principales de tierra y aterramiento pesado de subestaciones."),
        ("KS6", "Conector Poste de Puesta a Tierra Bronce 1 Cable KS6 (#10-#6 Cu) Anderson® Hubbell",
         "Anderson® KS/K2S", "Conector tipo poste (Ground Post) en aleación de cobre con perno 1/4\"-20 para conectar un cable de tierra a estructura o transformador.",
         {"RangoCableCu": "#10 a #7 Str. / #10 a #6 Sol.", "Esparrago": "1/4\"-20", "Cables": "1 conductor"},
         "Aterrizamiento de tableros, cercas metálicas y transformadores."),
        ("K2S6", "Conector Poste de Puesta a Tierra Bronce 2 Cables K2S6 (#10-#6 Cu) Anderson® Hubbell",
         "Anderson® KS/K2S", "Conector tipo poste doble para derivar o unir dos conductores de cobre a barra o estructura metálica.",
         {"RangoCableCu": "#10 a #7 Str. / #10 a #6 Sol.", "Esparrago": "1/4\"-20", "Cables": "2 conductores"},
         "Derivaciones de puesta a tierra en estructuras de subestación y telecomunicaciones."),
        ("KS4", "Conector Poste de Puesta a Tierra Bronce KS4 (#8-#4 Cu) Anderson® Hubbell",
         "Anderson® KS/K2S", "Conector poste en aleación de cobre para conductores hasta #4 AWG.",
         {"RangoCableCu": "#8 a #4 Cu", "Material": "Aleación de cobre"},
         "Conexión de cable de tierra a chasis de equipos y barras."),
        ("GC164", "Grapa de Tierra para Cinta o Trenza GC164 (Cinta/Trenza a #6 o Barra) Anderson® Hubbell",
         "Anderson® Telecom/Grounding", "Conector de bronce para equipotencialización de cinta o trenza de cobre en telecomunicaciones.",
         {"Aplicacion": "Cinta o trenza a cinta, #6 o barra", "Material": "Bronce"},
         "Equipotencialización en torres de telecomunicaciones y racks."),
        ("GC164P", "Grapa de Tierra Estañada para Cinta o Trenza GC164P Anderson® Hubbell",
         "Anderson® Telecom/Grounding", "Versión estañada de la grapa GC164 para unión segura con metales disímiles.",
         {"Aplicacion": "Cinta o trenza a barra/conductor", "Acabado": "Estañado"},
         "Sistemas de tierra en torres celulares y cuartos de equipos."),
        ("VS8HTJC", "Compuesto Conductivo Alta Temperatura Versa-Seal® HTJC VS8HTJC Botella 8 oz Anderson® Hubbell",
         "Anderson® Versa-Seal®", "Compuesto sellador sintético con partícula conductiva (gritted) de alta temperatura (-40°C a 250°C) para conexiones de compresión y cara a cara.",
         {"Presentacion": "Botella plástica 8 oz", "RangoTemperatura": "-40°C a +250°C (-40°F a +480°F)", "Tipo": "Con partícula conductiva (Gritted)"},
         "Conectores de compresión en conductores ACSS/ACSR/AAC y uniones de barra."),
        ("HTJC16", "Compuesto Conductivo Alta Temperatura Versa-Seal® HTJC16 Cartucho 16 oz Fargo® Hubbell",
         "Fargo® Versa-Seal®", "Compuesto sintético conductivo de alta temperatura en cartucho estándar de calafateo para aplicación en campo.",
         {"Presentacion": "Tubo cartucho (Caulk tube)", "RangoTemperatura": "-40°C a +250°C"},
         "Instalación de empalmes y terminales de compresión en líneas de transmisión y distribución."),
        ("VS8B", "Compuesto Antioxidante Eléctrico Sin Partícula Versa-Seal® VS8B Botella 8 oz Anderson® Hubbell",
         "Anderson® Versa-Seal®", "Compuesto antioxidante amarillo no tóxico libre de petróleo y sin partícula abrasiva, listado UL para aluminio y cobre en juntas empernadas y roscas.",
         {"Presentacion": "Botella plástica 8 oz", "RangoTemperatura": "-40°C a +149°C", "Color": "Amarillo", "Tipo": "Sin partícula (Non-gritted), UL Listed Al/Cu"},
         "Uniones empernadas cara a cara, grapas paralelas, roscas conduit y lubricación de capuchones EPDM."),
        ("VSG8B", "Compuesto Antioxidante Eléctrico Con Partícula Versa-Seal® VSG8B Botella 8 oz Anderson® Hubbell",
         "Anderson® Versa-Seal®", "Compuesto antioxidante azul con partícula conductiva (gritted) listado UL para romper película de óxido en conexiones por compresión.",
         {"Presentacion": "Botella plástica 8 oz", "RangoTemperatura": "-40°C a +149°C", "Color": "Azul", "Tipo": "Con partícula conductiva (Gritted), UL Listed Al/Cu"},
         "Terminales de compresión, empalmes y remates en aluminio y cobre."),
        ("GO53", "Separador de Línea Secundaria Tríplex GO53 Polietileno UV Hubbell",
         "Hubbell Other Products", "Separador dieléctrico de polietileno de alta densidad estabilizado contra rayos UV para separar conductores de acometida tríplex/cuádruplex.",
         {"Conductores": "3 (Tríplex, hasta 0.75\" diám.)", "Material": "Polietileno alta densidad estabilizado UV"},
         "Facilitar derivaciones y mantener separación mecánica en redes aéreas secundarias."),
        ("GO54", "Separador de Línea Secundaria Cuádruplex GO54 Polietileno UV Hubbell",
         "Hubbell Other Products", "Separador dieléctrico UV para 4 conductores en redes secundarias cuádruplex.",
         {"Conductores": "4 (Cuádruplex, hasta 0.75\" diám.)", "Material": "Polietileno alta densidad estabilizado UV"},
         "Distribución secundaria aérea cuádruplex para derivaciones ordenadas.")
    ]
    for code, name, series, desc, specs, app in grounding:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Seguridad Eléctrica y Puesta a Tierra",
            "Family": "Conectores de Puesta a Tierra y Compuestos Antioxidantes",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # E.7 Herramientas de Compresión y Pelacables (Sección DG)
    tools = [
        ("VCBP63", "Ponchadora Hidráulica a Batería sin Dados Versa-Crimp® Cabezal Abierto VCBP63 (#10 a 750 MCM) Anderson® Hubbell",
         "Anderson® Versa-Crimp® Tools", "Herramienta hidráulica electro-mecánica de 18V Li-Ion con cabezal abierto rotativo 360° de 4 punzones sin dados (dieless) para conectores Al/Cu hasta 750 MCM. Incluye 2 baterías, cargador y maletín.",
         {"RangoConductor": "#10 Str. a 750 MCM Al/Cu", "Alimentacion": "Batería 18V 3.0Ah Li-Ion (2 incluidas)", "Cabezal": "Abierto rotativo 360° sin dados", "PesoHerramienta": "5.99 kg (13.2 lbs)"},
         "Ponchado rápido en campo de terminales y empalmes de distribución sin cambio de dados."),
        ("VCBP6FT", "Ponchadora Hidráulica a Batería sin Dados Versa-Crimp® Flip-Top VCBP6FT (#10 a 750 MCM) Anderson® Hubbell",
         "Anderson® Versa-Crimp® Tools", "Herramienta electro-hidráulica 18V Li-Ion con pestillo Flip-Top abatible para retirar fácilmente conectores grandes en espacios reducidos.",
         {"RangoConductor": "#10 Str. a 750 MCM Al/Cu", "Alimentacion": "Batería 18V 3.0Ah Li-Ion (2 incluidas)", "Cabezal": "Flip-Top abatible 360° sin dados"},
         "Compresión de empalmes y terminales en subestaciones, zanjas y postes."),
        ("VC63SP", "Ponchadora Hidráulica Manual sin Dados Versa-Crimp® Cabezal Abierto VC63SP (#10 a 750 MCM) Anderson® Hubbell",
         "Anderson® Versa-Crimp® Tools", "Prensa hidráulica manual de dos etapas de bombeo rápido con cabezal abierto sin dados de 4 punzones para Al/Cu.",
         {"RangoConductor": "#10 Str. a 750 MCM Al/Cu", "Accionamiento": "Manual hidráulico 2 etapas", "Cabezal": "Abierto 360° sin dados", "Peso": "5.44 kg (12 lbs)"},
         "Cuadrillas de mantenimiento eléctrico y montaje de tableros."),
        ("VC6FTSP", "Ponchadora Hidráulica Manual sin Dados Versa-Crimp® Flip-Top VC6FTSP (#10 a 750 MCM) Anderson® Hubbell",
         "Anderson® Versa-Crimp® Tools", "Prensa hidráulica manual sin dados con cabezal abatible Flip-Top para Al/Cu hasta 750 MCM.",
         {"RangoConductor": "#10 Str. a 750 MCM Al/Cu", "Accionamiento": "Manual hidráulico 2 etapas", "Cabezal": "Flip-Top abatible"},
         "Instalación de conectores de distribución y fuerza."),
        ("VC7SP", "Ponchadora Hidráulica Manual sin Dados para Cobre VC7SP Cabezal Abierto Anderson® Hubbell",
         "Anderson® Versa-Crimp® Tools", "Prensa hidráulica manual dedicada para terminales y empalmes exclusivamente de cobre (serie VCELC/VHCL).",
         {"RangoConductor": "Solo Cobre (CU ONLY)", "Accionamiento": "Manual hidráulico 2 etapas", "Cabezal": "Abierto sin dados"},
         "Subestaciones y tableros con barrajes y alimentadores de cobre."),
        ("VC7FTSP", "Ponchadora Hidráulica Manual sin Dados para Cobre VC7FTSP Flip-Top Anderson® Hubbell",
         "Anderson® Versa-Crimp® Tools", "Prensa hidráulica manual Flip-Top sin dados para conectores exclusivamente de cobre.",
         {"RangoConductor": "Solo Cobre (CU ONLY)", "Cabezal": "Flip-Top abatible"},
         "Compresión en espacios estrechos de terminales pesados de cobre."),
        ("US16-7000", "Pelacables Accionado por Taladro US16-7000 (hasta 1.5\" / 38.1 mm) UtilityTool® Hubbell",
         "UtilityTool® Cable Strippers", "Herramienta pelacables accionada con taladro para remoción rápida de chaqueta en cables subterráneos y secundarios hasta 38.1 mm de diámetro.",
         {"DiametroCable": "Hasta 1.5\" (38.1 mm)", "Accionamiento": "Taladro estándar", "CuchillaRepuesto": "US16-7500"},
         "Preparación rápida de cables de media y baja tensión en campo."),
        ("US16-7010", "Pelacables Accionado por Taladro US16-7010 MAX (hasta 2.625\" / 66.7 mm) UtilityTool® Hubbell",
         "UtilityTool® Cable Strippers", "Herramienta pelacables de gran diámetro accionada por taladro para cables de potencia hasta 66.7 mm.",
         {"DiametroCable": "Hasta 2.625\" (66.7 mm)", "Accionamiento": "Taladro", "CuchillaRepuesto": "US16-7510"},
         "Cables subterráneos primarios de gran calibre."),
        ("US01-7100", "Pelacables Operable con Pértiga US01-7100 (0.625\" a 2.5\") UtilityTool® Hubbell",
         "UtilityTool® Cable Strippers", "Herramienta pelacables ajustable diseñada para operarse con pértiga aislada en conductores aéreos energizados.",
         {"DiametroCable": "0.625\" a 2.5\" (15.9 a 63.5 mm)", "Operacion": "Con pértiga aislada (Hotstick)"},
         "Trabajos en línea energizada sobre conductores recubiertos."),
        ("US07-7000", "Pelacables Secundario Ajustable Ripley® US07-7000 600-1000V (0.3\" a 1.375\") Hubbell",
         "UtilityTool® Ripley®", "Pelacables compacto para aislamiento THHN, XHHW y USE de 45 a 125 mils con cuchilla protegida sin necesidad de bujes.",
         {"DiametroCable": "0.3\" a 1.375\" (7.6 a 35 mm)", "Aislamientos": "THHN, XHHW, USE (45 a 125 mils)", "CuchillaRepuesto": "US07-7500"},
         "Preparación precisa de cables secundarios de 600-1000V en cortes finales o intermedios.")
    ]
    for code, name, series, desc, specs, app in tools:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Herramientas de Precisión Profesionales",
            "Family": "Herramientas Hidráulicas de Compresión y Pelacables",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # =========================================================================
    # F. SECCIONADORES AÉREOS DE MEDIA TENSIÓN OPERADOS CON PÉRTIGA (Catalog 14B)
    # =========================================================================
    switches_14b = [
        # M3 Distribution Class
        ("M3D66A", "Seccionador Cuchilla Monopolar Distribución M3D66A 15kV 110kV BIL 600A Polímero ESP Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador aéreo monopolar operable con pértiga (hookstick) de 600A continuos para sistemas de distribución hasta 15kV (110kV BIL), aisladores de polímero siliconado ESP™ y ganchos rompecarga.",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "600 A", "CorrienteMomentanea": "40,000 A", "Soportabilidad2s": "25,000 A sim.", "Aislamiento": "Polímero ESP™", "Base": "Distribución ranurada D (pernos 10\")"},
         "Seccionamiento manual aéreo de líneas de distribución de 13.8kV / 15kV en postes y crucetas."),
        ("M3D67A", "Seccionador Cuchilla Monopolar Distribución M3D67A 27kV 125kV BIL 600A Polímero ESP Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador monopolar aéreo de 600A para sistemas de 22.8kV / 27kV (125kV BIL) con contactos plateados y resortes inoxidables.",
         {"TensionNominal": "27 kV máx.", "BIL": "125 kV", "CorrienteContinua": "600 A", "CorrienteMomentanea": "40,000 A", "Aislamiento": "Polímero ESP™", "Norma": "RUS Listed"},
         "Seccionamiento de alimentadores aéreos de media tensión en 22.8kV / 27kV."),
        ("M3D68A", "Seccionador Cuchilla Monopolar Distribución M3D68A 38kV 150kV BIL 600A Polímero ESP Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador monopolar operable con pértiga de 600A para redes aéreas de 34.5kV / 38kV (150kV BIL).",
         {"TensionNominal": "38 kV máx.", "BIL": "150 kV", "CorrienteContinua": "600 A", "CorrienteMomentanea": "40,000 A", "Aislamiento": "Polímero ESP™"},
         "Líneas aéreas de subtransmisión y distribución primaria en 34.5kV."),
        ("M3D96A", "Seccionador Cuchilla Monopolar Distribución M3D96A 15kV 110kV BIL 900A Polímero ESP Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador aéreo monopolar de alta corriente 900A continuos para 15kV (110kV BIL) en polímero ESP™.",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "900 A", "CorrienteMomentanea": "40,000 A", "Soportabilidad2s": "25,000 A sim.", "Aislamiento": "Polímero ESP™"},
         "Salidas troncales de subestación y alimentadores principales de 13.8kV."),
        ("M3D97A", "Seccionador Cuchilla Monopolar Distribución M3D97A 27kV 125kV BIL 900A Polímero ESP Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador monopolar aéreo de 900A para 27kV (125kV BIL).",
         {"TensionNominal": "27 kV máx.", "BIL": "125 kV", "CorrienteContinua": "900 A", "CorrienteMomentanea": "40,000 A", "Aislamiento": "Polímero ESP™"},
         "Troncales aéreas de media tensión de alta carga en 22.8kV."),
        ("M3D98A", "Seccionador Cuchilla Monopolar Distribución M3D98A 38kV 150kV BIL 900A Polímero ESP Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador aéreo de 900A para sistemas de 34.5kV / 38kV (150kV BIL) operable con pértiga.",
         {"TensionNominal": "38 kV máx.", "BIL": "150 kV", "CorrienteContinua": "900 A", "CorrienteMomentanea": "40,000 A", "Aislamiento": "Polímero ESP™"},
         "Alimentadores troncales pesados de 34.5kV."),
        ("M3D62A", "Seccionador Cuchilla Monopolar Distribución M3D62A 15kV 110kV BIL 600A Porcelana Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador monopolar aéreo de 600A a 15kV con aisladores de porcelana NEMA.",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "600 A", "Aislamiento": "Porcelana"},
         "Redes aéreas de distribución con especificación tradicional en porcelana."),
        ("M3D63A", "Seccionador Cuchilla Monopolar Distribución M3D63A 27kV 125kV BIL 600A Porcelana Chance® Hubbell",
         "Chance® M3 Distribution", "Seccionador monopolar aéreo de 600A a 27kV con aisladores de porcelana.",
         {"TensionNominal": "27 kV máx.", "BIL": "125 kV", "CorrienteContinua": "600 A", "Aislamiento": "Porcelana"},
         "Seccionamiento de circuitos de distribución aérea en 27kV."),

        # M3S Station Class
        ("M3S66", "Seccionador de Subestación M3S66 15kV 110kV BIL 600A Polímero ESP Chance® Hubbell",
         "Chance® M3S Station", "Seccionador monopolar clase subestación (círculo de pernos 3\") para 15kV 600A operable con pértiga sobre pórtico o estructura.",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "600 A", "CirculoPernos": "3\" (76 mm)", "Aislamiento": "Polímero ESP™"},
         "Aislamiento de equipos y barras en subestaciones eléctricas de 13.8kV."),
        ("M3S96", "Seccionador de Subestación M3S96 15kV 110kV BIL 900A Polímero ESP Chance® Hubbell",
         "Chance® M3S Station", "Seccionador clase subestación de 900A continuos para 15kV (110kV BIL).",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "900 A", "CirculoPernos": "3\" (76 mm)", "Aislamiento": "Polímero ESP™"},
         "Salidas de bahía y seccionamiento de barras en subestaciones."),
        ("M3S68", "Seccionador de Subestación M3S68 27kV 150kV BIL 600A Polímero ESP Chance® Hubbell",
         "Chance® M3S Station", "Seccionador clase subestación de 600A para 27kV con nivel básico de aislamiento de 150kV BIL.",
         {"TensionNominal": "27 kV máx.", "BIL": "150 kV", "CorrienteContinua": "600 A", "CirculoPernos": "3\" (76 mm)"},
         "Subestaciones de distribución en 22.8kV / 27kV."),
        ("M3S98", "Seccionador de Subestación M3S98 27kV 150kV BIL 900A Polímero ESP Chance® Hubbell",
         "Chance® M3S Station", "Seccionador clase subestación de 900A para 27kV con 150kV BIL.",
         {"TensionNominal": "27 kV máx.", "BIL": "150 kV", "CorrienteContinua": "900 A", "CirculoPernos": "3\" (76 mm)"},
         "Bahías de salida y bypass en subestaciones de 27kV."),

        # M3C Single-Insulator
        ("M3C156B", "Seccionador Monoaislador Polimérico M3C156B 15kV 110kV BIL 600A Soporte NEMA B Chance® Hubbell",
         "Chance® M3C Single-Insulator", "Seccionador compacto de un solo aislador polimérico ESP™ de 600A para 15kV, se monta en cruceta de forma idéntica a un cortacircuitos.",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "600 A", "Soporte": "NEMA B para cruceta", "Aislamiento": "Polímero ESP™"},
         "Seccionamiento económico en líneas aéreas de 13.8kV reemplazando cortacircuitos por cuchilla."),
        ("M3C256B", "Seccionador Monoaislador Polimérico M3C256B 27kV 125kV BIL 600A Soporte NEMA B Chance® Hubbell",
         "Chance® M3C Single-Insulator", "Seccionador compacto monoaislador de 600A para redes de 27kV (125kV BIL).",
         {"TensionNominal": "27 kV máx.", "BIL": "125 kV", "CorrienteContinua": "600 A", "Soporte": "NEMA B"},
         "Apertura de derivaciones aéreas en redes de 22.8kV."),
        ("M3C356B", "Seccionador Monoaislador Polimérico M3C356B 38kV 150kV BIL 600A Soporte NEMA B Chance® Hubbell",
         "Chance® M3C Single-Insulator", "Seccionador compacto monoaislador de 600A para líneas de 34.5kV / 38kV (150kV BIL).",
         {"TensionNominal": "38 kV máx.", "BIL": "150 kV", "CorrienteContinua": "600 A", "Soporte": "NEMA B"},
         "Seccionamiento en redes aéreas de 34.5kV con montaje tipo cortacircuitos."),
        ("M3C159B", "Seccionador Monoaislador Polimérico M3C159B 15kV 110kV BIL 900A Soporte NEMA B Chance® Hubbell",
         "Chance® M3C Single-Insulator", "Seccionador monoaislador de alta capacidad 900A para circuitos de 15kV.",
         {"TensionNominal": "15 kV máx.", "BIL": "110 kV", "CorrienteContinua": "900 A", "Soporte": "NEMA B"},
         "Líneas aéreas primarias de 13.8kV de alta corriente."),
        ("M3C259B", "Seccionador Monoaislador Polimérico M3C259B 27kV 125kV BIL 900A Soporte NEMA B Chance® Hubbell",
         "Chance® M3C Single-Insulator", "Seccionador monoaislador de 900A para 27kV (125kV BIL).",
         {"TensionNominal": "27 kV máx.", "BIL": "125 kV", "CorrienteContinua": "900 A", "Soporte": "NEMA B"},
         "Alimentadores troncales de 22.8kV / 27kV."),

        # ALTD Line Tension
        ("ALTD06200R", "Seccionador de Tensión en Línea ALTD06200R 15-38kV 200kV BIL 600A Chance® Hubbell",
         "Chance® ALTD Line Tension", "Seccionador instalado directamente en el vano de la línea aérea bajo tensión mecánica (15,000 lbs resistencia última), 600A y 200kV BIL hasta 38kV.",
         {"TensionNominal": "15 a 38 kV", "BIL": "200 kV", "CorrienteContinua": "600 A", "CorrienteMomentanea": "40,000 A", "ResistenciaUltima": "15,000 lbs (6,804 kg)", "Norma": "RUS Listed"},
         "Seccionamiento en línea sin requerir crucetas ni aisladores adicionales en el poste."),
        ("ALTD06200RL", "Seccionador de Tensión en Línea con Cámara Apagachispas ALTD06200RL 600A 200kV BIL Chance® Hubbell",
         "Chance® ALTD Line Tension", "Seccionador en línea de 600A 200kV BIL equipado con cámara interruptora rompecarga (Arc Chute) de 600A para apertura bajo carga.",
         {"TensionNominal": "15 a 38 kV", "BIL": "200 kV", "CorrienteContinua": "600 A", "Interrupter": "Cámara Arc Chute 600A", "ResistenciaUltima": "15,000 lbs"},
         "Apertura segura bajo carga directamente sobre líneas aéreas energizadas."),
        ("ALTD09200R", "Seccionador de Tensión en Línea ALTD09200R 15-38kV 200kV BIL 900A Chance® Hubbell",
         "Chance® ALTD Line Tension", "Seccionador en línea para 900A continuos y 200kV BIL con 15,000 lbs de resistencia mecánica.",
         {"TensionNominal": "15 a 38 kV", "BIL": "200 kV", "CorrienteContinua": "900 A", "CorrienteMomentanea": "40,000 A", "ResistenciaUltima": "15,000 lbs (6,804 kg)"},
         "Seccionamiento en vanos de alimentadores primarios pesados de hasta 38kV."),

        # BP3, BPF, BPR & Accessories
        ("BP3R1M", "Seccionador Bypass para Reconectador BP3R1M 15kV 110kV BIL 600A Montaje en Poste Chance® Hubbell",
         "Chance® BP3 Bypass", "Conjunto integrado de 3 cuchillas sobre base común (1 bypass + 2 seccionadoras) para aislar y puentear un reconectador en poste sin interrumpir el servicio.",
         {"TensionNominal": "15 kV (17.1 kV máx.)", "BIL": "110 kV", "CorrienteContinua": "600 A", "AperturaBypass": "Derecha angulada", "Montaje": "Soporte para poste (M)"},
         "Mantenimiento programado y pruebas de reconectadores en líneas vivas de 13.8kV."),
        ("BP3R2M", "Seccionador Bypass para Reconectador BP3R2M 27kV 125kV BIL 600A Montaje en Poste Chance® Hubbell",
         "Chance® BP3 Bypass", "Seccionador bypass tri-cuchilla de 600A para reconectadores en redes de 27kV (125kV BIL).",
         {"TensionNominal": "27 kV (29 kV máx.)", "BIL": "125 kV", "CorrienteContinua": "600 A", "Montaje": "Soporte para poste (M)"},
         "Bypass continuo de reconectadores en redes aéreas de 22.8kV."),
        ("BP3R4M", "Seccionador Bypass para Reconectador BP3R4M 38kV 150kV BIL 600A Montaje en Poste Chance® Hubbell",
         "Chance® BP3 Bypass", "Seccionador bypass de 600A para reconectadores de 34.5kV / 38kV (150kV BIL).",
         {"TensionNominal": "38 kV máx.", "BIL": "150 kV", "CorrienteContinua": "600 A", "Montaje": "Soporte para poste (M)"},
         "Aislamiento de reconectadores en líneas de 34.5kV sin corte de energía."),
        ("BP3R5M", "Seccionador Bypass para Reconectador BP3R5M 15kV 110kV BIL 900A Montaje en Poste Chance® Hubbell",
         "Chance® BP3 Bypass", "Seccionador bypass de alta corriente 900A para reconectadores en redes de 15kV.",
         {"TensionNominal": "15 kV", "BIL": "110 kV", "CorrienteContinua": "900 A", "Montaje": "Soporte para poste (M)"},
         "Reconectadores en cabeceras de alimentadores de alta carga."),
        ("BP3R8M", "Seccionador Bypass para Reconectador BP3R8M 34.5kV 150kV BIL 900A Montaje en Poste Chance® Hubbell",
         "Chance® BP3 Bypass", "Seccionador bypass de 900A para sistemas de 34.5kV (150kV BIL).",
         {"TensionNominal": "34.5 kV (38 kV máx.)", "BIL": "150 kV", "CorrienteContinua": "900 A", "Montaje": "Soporte para poste (M)"},
         "Bypass de reconectadores en troncales primarias de 34.5kV."),
        ("BPFR11", "Seccionador Bypass con Portafusible para Reconectador de Subestación BPFR11 15kV 100A Chance® Hubbell",
         "Chance® BPF Station Bypass", "Seccionador de subestación de 600A en serie con portafusible Tipo C de 100A para proteger el circuito mientras el reconectador está fuera de servicio.",
         {"TensionNominal": "15 kV", "BIL": "110 kV", "CorrienteBypass": "600 A", "Portafusible": "100 A Tipo C (lado derecho)"},
         "Mantenimiento protegido de reconectadores instalados en subestaciones de 15kV."),
        ("BPFR22", "Seccionador Bypass con Portafusible para Reconectador de Subestación BPFR22 27kV 200A Chance® Hubbell",
         "Chance® BPF Station Bypass", "Seccionador de subestación de 600A con portafusible Tipo C de 200A para redes de 27kV (150kV BIL).",
         {"TensionNominal": "27 kV", "BIL": "150 kV", "CorrienteBypass": "600 A", "Portafusible": "200 A Tipo C (lado derecho)"},
         "Mantenimiento protegido de reconectadores en subestaciones de 22.8kV / 27kV."),
        ("T710112T", "Portafusible de Repuesto Tipo C T710112T 15kV 100A para Seccionador BPF Chance® Hubbell",
         "Chance® BPF Accesorios", "Tubo portafusible de repuesto Tipo C de 100A para seccionador bypass BPF de 15kV.",
         {"TensionNominal": "15 kV", "Corriente": "100 A", "Tipo": "Portafusible Tipo C"},
         "Repuesto para seccionadores fusibles BPF en subestaciones."),
        ("T710143T", "Portafusible de Repuesto Tipo C T710143T 15kV 200A para Seccionador BPF Chance® Hubbell",
         "Chance® BPF Accesorios", "Tubo portafusible de repuesto Tipo C de 200A para seccionador BPF de 15kV.",
         {"TensionNominal": "15 kV", "Corriente": "200 A", "Tipo": "Portafusible Tipo C"},
         "Repuesto de 200A para seccionadores de subestación 15kV."),
        ("BPRD061", "Seccionador Bypass Secuencial para Regulador BPRD061 15kV 110kV BIL 600A Chance® Hubbell",
         "Chance® BPR Regulator Bypass", "Seccionador bypass automático secuencial de un solo tirón (single-pull): ejecuta las 4 maniobras en secuencia obligatoria para puentear y aislar reguladores de tensión de 15kV sin error del operador.",
         {"TensionNominal": "15 kV (17.1 kV máx.)", "BIL": "110 kV", "CorrienteContinua": "600 A", "Operacion": "Secuencia automática en 1 tirón", "Aislamiento": "Polímero ESP™"},
         "Aislamiento y mantenimiento seguro de reguladores de voltaje en redes de 13.8kV / 15kV."),
        ("BPRD062", "Seccionador Bypass Secuencial para Regulador BPRD062 27kV 150kV BIL 600A Chance® Hubbell",
         "Chance® BPR Regulator Bypass", "Seccionador bypass secuencial de distribución de 600A para reguladores de tensión de 27kV (150kV BIL).",
         {"TensionNominal": "27 kV (29 kV máx.)", "BIL": "150 kV", "CorrienteContinua": "600 A", "Operacion": "Secuencia automática 1 tirón"},
         "Reguladores de tensión aéreos en alimentadores de 22.8kV / 27kV."),
        ("BPRD063", "Seccionador Bypass Secuencial para Regulador BPRD063 38kV 150kV BIL 600A Chance® Hubbell",
         "Chance® BPR Regulator Bypass", "Seccionador bypass secuencial de 600A para reguladores en sistemas de 34.5kV / 38kV.",
         {"TensionNominal": "38 kV máx.", "BIL": "150 kV", "CorrienteContinua": "600 A", "Operacion": "Secuencia automática 1 tirón"},
         "Reguladores de tensión en redes aéreas de 34.5kV."),
        ("BPRS061", "Seccionador Bypass de Subestación para Regulador BPRS061 15kV 150kV BIL 600A Chance® Hubbell",
         "Chance® BPR Regulator Bypass", "Seccionador bypass secuencial clase subestación de 600A para 15kV con aisladores de poste TR.",
         {"TensionNominal": "15 kV", "BIL": "150 kV", "CorrienteContinua": "600 A", "Montaje": "Estructura de subestación"},
         "Reguladores de tensión instalados en bahías de subestación."),
        ("BPRS121", "Seccionador Bypass de Subestación para Regulador BPRS121 15kV 150kV BIL 1200A Chance® Hubbell",
         "Chance® BPR Regulator Bypass", "Seccionador bypass secuencial de alta capacidad 1200A para reguladores de subestación de 15kV.",
         {"TensionNominal": "15 kV", "BIL": "150 kV", "CorrienteContinua": "1,200 A", "Montaje": "Estructura de subestación"},
         "Subestaciones de alta demanda con bancos de reguladores de 1200A."),
        ("BPRS122", "Seccionador Bypass de Subestación para Regulador BPRS122 29/38kV 200kV BIL 1200A Chance® Hubbell",
         "Chance® BPR Regulator Bypass", "Seccionador bypass secuencial de 1200A para reguladores de subestación de 29/38kV (200kV BIL).",
         {"TensionNominal": "29 / 38 kV", "BIL": "200 kV", "CorrienteContinua": "1,200 A", "Montaje": "Estructura de subestación"},
         "Subestaciones primarias de 34.5kV con regulación automática de tensión."),
        ("ATC1343", "Conector Terminal Ranura Paralela ATC1343 (#2 a 500 MCM Al/Cu) para Seccionadores Chance® Hubbell",
         "Chance® M3 Accesorios", "Juego de conector terminal ranura paralela en aluminio estañado para palas NEMA de seccionadores M3/BP3/ALTD, acepta cobre o aluminio #2 a 500 kcmil.",
         {"RangoConductor": "#2 AWG a 500 kcmil Al/Cu", "Compatibilidad": "Seccionadores M3, M3S, M3C, ALTD, BP3, BPF"},
         "Conexión de conductores a terminales de seccionadores aéreos de media tensión."),
        ("P8070181P", "Pestillo de Posición Abierta Acero Inoxidable P8070181P para Seccionador M3 Chance® Hubbell",
         "Chance® M3 Accesorios", "Seguro de acero inoxidable que mantiene la cuchilla del seccionador M3 retenida a 160° en posición abierta.",
         {"Material": "Acero Inoxidable", "AnguloRetencion": "160° abierto", "Compatibilidad": "Seccionadores M3 / M3S"},
         "Seguridad mecánica contra cierre accidental en cuchillas abiertas."),
        ("P8070166P", "Espárrago Bypass Aleación de Cobre P8070166P para Seccionador M3 Chance® Hubbell",
         "Chance® M3 Accesorios", "Espárrago de derivación (Bypass Stud) en aleación de cobre para puentes temporales en seccionadores M3.",
         {"Material": "Aleación de cobre", "Compatibilidad": "Seccionadores M3 / M3S"},
         "Puenteo temporal con pértiga de equipos de línea.")
    ]
    for code, name, series, desc, specs, app in switches_14b:
        products.append({
            "Code": code, "Name": name,
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Seccionadores Aéreos de Media Tensión",
            "Series": series, "Description": desc,
            "TechnicalSpecs": _specs(specs), "Application": app
        })

    # =========================================================================
    # EJEMPLOS DE DUPLICADOS DE SECCIÓN CRUZADA DETECTADOS EN CATÁLOGOS
    # (Se incluyen para demostrar la consolidación automática y no dejar duplicados)
    # =========================================================================
    cross_section_duplicates = [
        # HBL2311SW aparece en Sección C (Twist-Lock) y Sección D (Watertight)
        {
            "Code": "HBL2311SW",
            "Name": "Clavija Hermética Watertight Safety-Shroud® HBL2311SW 20A 125V NEMA L5-20P IP66 Hubbell",
            "BusinessLine": "Tomas y Conectores Industriales",
            "Family": "Tomacorrientes y Clavijas Media Vuelta (Twist-Lock)",
            "Series": "Watertight Safety-Shroud®",
            "Description": "Clavija hermética IP66 Sección D.",
            "TechnicalSpecs": _specs({"ConfiguracionNEMA": "L5-20P"}),
            "Application": "Uso general."
        },
        # GFSG8300W aparece en Sección M (GFCI) y Sección N (Hospital Products)
        {
            "Code": "GFSG8300W",
            "Name": "Tomacorriente GFCI Grado Hospitalario GFSG8300W 20A 125V Blanco Hubbell",
            "BusinessLine": "Protección y Distribución Eléctrica",
            "Family": "Tomacorrientes de Falla a Tierra y Arco (GFCI / AFCI)",
            "Series": "AUTOGUARD® Hospital Grade",
            "Description": "Tomacorriente GFCI Grado Hospitalario Sección N.",
            "TechnicalSpecs": _specs({"ConfiguracionNEMA": "5-20R"}),
            "Application": "Hospitales."
        },
        # HBLS4100R5W aparece en Sección H (Pin & Sleeve) y Sección L (Safety Products)
        {
            "Code": "HBLS4100R5W",
            "Name": "Toma Empotrable Switch-Rated HBLS4100R5W 100A Hubbell",
            "BusinessLine": "Tomas y Conectores Industriales",
            "Family": "Conectores Pin & Sleeve (IEC 60309)",
            "Series": "Advantage™ Switch-Rated",
            "Description": "Toma Switch-Rated Sección L.",
            "TechnicalSpecs": _specs({"Corriente": "100 A"}),
            "Application": "Seguridad industrial."
        },
        # GC5006 aparece en Sección DD (General Use) y Sección DH (Telecom & Grounding)
        {
            "Code": "GC5006",
            "Name": "Conector Prensa Bronce GC5006 (#10-#6 Cu) Anderson® Hubbell",
            "BusinessLine": "Seguridad Eléctrica y Puesta a Tierra",
            "Family": "Conectores de Puesta a Tierra y Compuestos Antioxidantes",
            "Series": "Anderson® GC5000",
            "Description": "Conector bronce Sección DH.",
            "TechnicalSpecs": _specs({"RangoConductor": "#10-#6 Cu"}),
            "Application": "Puesta a tierra."
        }
    ]
    products.extend(cross_section_duplicates)

    return products


def deduplicate_catalog(raw_products):
    """
    Capa 1 de deduplicación: consolida productos repetidos entre secciones cruzadas
    conservando la ficha técnica con descripción y especificaciones más ricas.
    """
    seen = {}
    duplicates = []

    for p in raw_products:
        key = p["Code"].strip().upper()
        if key in seen:
            duplicates.append(key)
            existing = seen[key]
            # Conservar la versión más completa (mayor riqueza descriptiva y técnica)
            score_new = len(p.get("Description", "")) + len(p.get("TechnicalSpecs", ""))
            score_old = len(existing.get("Description", "")) + len(existing.get("TechnicalSpecs", ""))
            if score_new > score_old:
                seen[key] = p
        else:
            seen[key] = p

    print("\n[CAPA 1 - DEDUPLICACIÓN EN MEMORIA HUBBELL]")
    print(f"  Registros analizados: {len(raw_products)}")
    print(f"  Duplicados cruzados detectados y consolidados: {len(duplicates)}")
    if duplicates:
        print(f"  Códigos consolidados: {duplicates}")
    print(f"  Total productos únicos Hubbell: {len(seen)}")
    return list(seen.values())


def populate_database(db_path, products):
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
        if code_u in existing_map and existing_map[code_u] != "Hubbell":
            collisions.append((p["Code"], existing_map[code_u]))

    if collisions:
        conn.close()
        raise RuntimeError(f"COLISIÓN DE CÓDIGOS CON OTRA MARCA DETECTADA en {db_path}: {collisions}")

    inserted = 0
    updated = 0

    for p in products:
        code_u = p["Code"].strip().upper()
        if code_u in existing_map:
            # Preservar Id, SearchCount, LastQueriedAt y CreatedAt
            cur.execute("""
                UPDATE ProductsCatalog
                SET Brand = 'Hubbell',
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
                p["Description"], p["TechnicalSpecs"], p["Application"], code_u
            ))
            updated += 1
        elif has_telemetry:
            cur.execute("""
                INSERT INTO ProductsCatalog (
                    Brand, BusinessLine, Family, Series, Code, Name,
                    Description, TechnicalSpecs, Application, Status, SearchCount, LastQueriedAt
                ) VALUES ('Hubbell', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible', 0, NULL);
            """, (
                p["BusinessLine"], p["Family"], p["Series"], p["Code"].strip(),
                p["Name"], p["Description"], p["TechnicalSpecs"], p["Application"]
            ))
            inserted += 1
        else:
            cur.execute("""
                INSERT INTO ProductsCatalog (
                    Brand, BusinessLine, Family, Series, Code, Name,
                    Description, TechnicalSpecs, Application, Status
                ) VALUES ('Hubbell', ?, ?, ?, ?, ?, ?, ?, ?, 'Disponible');
            """, (
                p["BusinessLine"], p["Family"], p["Series"], p["Code"].strip(),
                p["Name"], p["Description"], p["TechnicalSpecs"], p["Application"]
            ))
            inserted += 1

    conn.commit()
    print(f"  Resultado Hubbell -> Insertados: {inserted}, Actualizados: {updated}")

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
    raw = get_hubbell_raw_catalog()
    clean_products = deduplicate_catalog(raw)

    ok_count = 0
    for db_path in DB_PATHS:
        if populate_database(db_path, clean_products):
            ok_count += 1

    print(f"\nSincronización Hubbell completada con éxito en {ok_count}/{len(DB_PATHS)} bases de datos.")


if __name__ == "__main__":
    main()
