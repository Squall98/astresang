# -*- coding: utf-8 -*-
"""Lit le journal des blocages du pare-feu (posé par bloquer_internet.ps1) et liste les tentatives de SORTIE vers
Internet : date, adresse et port visés. Sans droits administrateur. Le nom du programme est dans l'événement 5157 du
journal Sécurité (Observateur d'événements, en administrateur).

    python outils\\zero-ankama\\lire_blocages.py [--depuis "2026-11-23 01:00"] [--journal <chemin>]
"""
import argparse
import collections
import ipaddress
import pathlib
import sys

# Copie lisible (le vrai journal est réservé aux administrateurs), refaite toutes les 5 min par une tâche planifiée.
JOURNAL = pathlib.Path(r"C:\ProgramData\Astresang\pare-feu\lisible\pfirewall.log")

p = argparse.ArgumentParser()
p.add_argument("--depuis", default="")
p.add_argument("--journal", default=str(JOURNAL))
a = p.parse_args()

chemins = [pathlib.Path(a.journal), pathlib.Path(a.journal + ".old")]
lignes = []
for c in chemins:
    if c.exists():
        lignes += c.read_text(encoding="ascii", errors="replace").splitlines()
if not lignes:
    sys.exit(f"Aucun journal : {a.journal} (bloquer_internet.ps1 lancé en administrateur ?)")

champs, sorties = [], []
for l in lignes:
    if l.startswith("#Fields:"):
        champs = l.split()[1:]
        continue
    if l.startswith("#") or not champs:
        continue
    v = dict(zip(champs, l.split()))
    if v.get("action") != "DROP" or v.get("path") != "SEND":
        continue
    quand = f"{v.get('date')} {v.get('time')}"
    if a.depuis and quand < a.depuis:
        continue
    try:
        ip = ipaddress.ip_address(v.get("dst-ip", ""))
    except ValueError:
        continue
    if ip.is_private or ip.is_loopback or ip.is_link_local or ip.is_multicast:
        continue
    sorties.append((quand, str(ip), v.get("dst-port"), v.get("protocol"), v.get("src-port")))

print(f"{len(sorties)} tentative(s) de sortie vers Internet bloquée(s)")
for (ip, port), n in collections.Counter((s[1], s[2]) for s in sorties).most_common(30):
    premiere = next(s[0] for s in sorties if s[1] == ip and s[2] == port)
    print(f"  {n:5} × {ip}:{port}  (première : {premiere})")
