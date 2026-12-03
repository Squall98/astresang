"""Analyse d'une séance enregistrée par surveiller.ps1 (zéro Ankama, étape D0-01).

Lit dans le dossier de la séance :
  etw.xml               trace Kernel-Network (connexions par programme), DNS-Client, Kernel-Process
  programmes-*.json     les programmes vus (nom, chemin)
  paquets*.pcapng       la capture pktmon

Ne garde que les programmes du projet : ceux qui tournent depuis une des --racines (E:\\ par défaut),
crashpad_handler.exe et UnityCrashHandler64.exe, et tout ce qu'ils lancent. Écrit :
  RESUME.md / resume.json   par programme : chaque adresse jointe, son nom (DNS), octets, local ou Internet
  capture-filtree.pcapng    seulement les paquets de ces programmes vers Internet et leurs requêtes DNS
                            (le reste de la capture, le trafic personnel du PC, n'y est pas)

    python -I analyser_capture.py --dossier <séance> [--racines E:\\ D:\\autre]
"""
import argparse
import ipaddress
import json
import re
import struct
import sys
from collections import defaultdict
from pathlib import Path

NOMS_SURVEILLES = {"crashpad_handler.exe", "unitycrashhandler64.exe", "dofus.exe"}
# Kernel-Network : identifiant -> (protocole, sens)
NET = {
    10: ("TCP", "envoi"), 26: ("TCP", "envoi"),
    11: ("TCP", "reçu"), 27: ("TCP", "reçu"),
    12: ("TCP", "connexion"), 28: ("TCP", "connexion"),
    13: ("TCP", "fin"), 29: ("TCP", "fin"),
    14: ("TCP", "renvoi"), 30: ("TCP", "renvoi"),
    15: ("TCP", "acceptée"), 31: ("TCP", "acceptée"),
    16: ("TCP", "reconnexion"), 32: ("TCP", "reconnexion"),
    18: ("TCP", "copie"), 34: ("TCP", "copie"),
    42: ("UDP", "envoi"), 58: ("UDP", "envoi"),
    43: ("UDP", "reçu"), 59: ("UDP", "reçu"),
}


def lire_json(chemin: Path):
    if not chemin.exists():
        return []
    texte = chemin.read_text(encoding="utf-8-sig")
    donnees = json.loads(texte) if texte.strip() else []
    return donnees if isinstance(donnees, list) else [donnees]


def genre_adresse(ip: str) -> str:
    try:
        a = ipaddress.ip_address(ip)
    except ValueError:
        return "?"
    if a.is_loopback or a.is_unspecified:
        return "local"
    if a.is_private or a.is_link_local:
        return "réseau de la maison"
    return "Internet"


def chemin_dos(image: str, lecteurs: dict) -> str:
    for appareil, lettre in lecteurs.items():
        if image.lower().startswith(appareil.lower() + "\\"):
            return lettre + image[len(appareil):]
    return image


RX_PROV = re.compile(r'<Provider Name="([^"]+)"')
RX_ID = re.compile(r"<EventID>(\d+)</EventID>")
RX_HEURE = re.compile(r'<TimeCreated SystemTime="([^"]+)"')
RX_EXEC = re.compile(r'<Execution ProcessID="(\d+)"')
RX_DATA = re.compile(r'<Data Name="([^"]+)">([^<]*)</Data>')
UDP_RECU = {43, 59}  # pour ces deux-là, Windows met l'adresse distante dans saddr


def evenements(xml: Path):
    """Lit etw.xml ligne par ligne (il fait plusieurs Go) et rend chaque <Event> en texte."""
    with xml.open(encoding="utf-8", errors="replace") as f:
        morceaux = None
        for ligne in f:
            if morceaux is None:
                if ligne.startswith("<Event "):
                    morceaux = [ligne]
                continue
            morceaux.append(ligne)
            if ligne.startswith("</Event>"):
                yield "".join(morceaux)
                morceaux = None


def lire_trace(xml: Path, lecteurs: dict, programmes: dict, du_projet):
    """Parcourt etw.xml une seule fois.

    programmes (pid -> {nom, chemin, parent}) est complété par les programmes lancés pendant la
    séance ; du_projet(pid) dit si un programme est suivi. Le réseau est cumulé au fil de la lecture,
    et seulement pour les programmes suivis : la trace contient tout le trafic du PC.
    Renvoie (flux, nom_de_ip, noms_par_pid).
    """
    flux = {}                          # (pid, proto, distante, port) -> cumul
    nom_de_ip = defaultdict(set)       # ip -> noms DNS qui l'ont donnée
    noms_par_pid = defaultdict(set)    # pid suivi -> noms demandés
    suivis_cache = {}

    def suivi(pid):
        if pid not in suivis_cache:
            suivis_cache[pid] = du_projet(pid)
        return suivis_cache[pid]

    for ev in evenements(xml):
        m = RX_PROV.search(ev)
        if not m:
            continue
        prov = m.group(1)
        eid = int(RX_ID.search(ev).group(1))
        if prov == "Microsoft-Windows-Kernel-Network":
            if eid not in NET:
                continue
            data = dict(RX_DATA.findall(ev))
            pid = int(data.get("PID", "0").strip() or 0)
            if not suivi(pid):
                continue
            proto, sens = NET[eid]
            if eid in UDP_RECU:
                distante, port = data.get("saddr", ""), int(data.get("sport", "0").strip() or 0)
                local = int(data.get("dport", "0").strip() or 0)
            else:
                distante, port = data.get("daddr", ""), int(data.get("dport", "0").strip() or 0)
                local = int(data.get("sport", "0").strip() or 0)
            heure = RX_HEURE.search(ev).group(1)
            f = flux.setdefault((pid, proto, distante, port),
                                {"connexions": 0, "envoye": 0, "recu": 0, "premier": heure, "dernier": heure,
                                 "ports_locaux": set()})
            f["dernier"] = heure
            f["ports_locaux"].add(local)
            taille = int(data.get("size", "0").strip() or 0)
            if sens == "connexion":
                f["connexions"] += 1
            elif sens == "envoi":
                f["envoye"] += taille
            elif sens == "reçu":
                f["recu"] += taille
        elif prov == "Microsoft-Windows-DNS-Client" and eid in (3006, 3008):
            data = dict(RX_DATA.findall(ev))
            nom = data.get("QueryName", "").strip().lower().rstrip(".")
            if eid == 3008:
                for ip in adresses_des_resultats(data.get("QueryResults", "")):
                    nom_de_ip[ip].add(nom)
            pid = int(data.get("ClientPID", "0").strip() or 0) or int(RX_EXEC.search(ev).group(1))
            if nom and suivi(pid):
                noms_par_pid[pid].add(nom)
        elif prov == "Microsoft-Windows-Kernel-Process" and eid == 1:
            data = dict(RX_DATA.findall(ev))
            pid = int(data.get("ProcessID", "0").strip() or 0)
            image = chemin_dos(data.get("ImageName", "").strip(), lecteurs)
            programmes[pid] = {"nom": Path(image).name, "chemin": image,
                               "parent": int(data.get("ParentProcessID", "0").strip() or 0),
                               "debut": RX_HEURE.search(ev).group(1)}
            suivis_cache.pop(pid, None)  # un numéro de programme peut resservir
    return flux, nom_de_ip, noms_par_pid


def adresses_des_resultats(texte: str):
    """« type: 5 x.cdn.com;::ffff:1.2.3.4;5.6.7.8; » -> {1.2.3.4, 5.6.7.8}"""
    ips = set()
    for morceau in texte.split(";"):
        morceau = morceau.strip()
        if morceau.startswith("::ffff:"):
            morceau = morceau[7:]
        try:
            ips.add(str(ipaddress.ip_address(morceau)))
        except ValueError:
            pass
    return ips


# --- pcapng : juste ce qu'il faut pour trier les paquets par adresse ---

def blocs_pcapng(chemin: Path):
    """Lit le fichier bloc par bloc (une capture fait plusieurs Go)."""
    boutisme = "<"
    with chemin.open("rb") as f:
        while True:
            entete = f.read(12)
            if len(entete) < 12:
                break
            type_bloc = struct.unpack_from(boutisme + "I", entete, 0)[0]
            if type_bloc == 0x0A0D0D0A:
                boutisme = "<" if entete[8:12] == b"\x4d\x3c\x2b\x1a" else ">"
            longueur = struct.unpack_from(boutisme + "I", entete, 4)[0]
            if longueur < 12:
                break
            yield type_bloc, entete + f.read(longueur - 12), boutisme


def adresses_paquet(trame: bytes, lien: int):
    """(source, destination, protocole, port source, port destination, charge) ou None."""
    p = 0
    if lien == 1:  # Ethernet
        if len(trame) < 14:
            return None
        eth = struct.unpack_from(">H", trame, 12)[0]
        p = 14
        while eth in (0x8100, 0x88A8) and len(trame) >= p + 4:
            eth = struct.unpack_from(">H", trame, p + 2)[0]
            p += 4
        if eth not in (0x0800, 0x86DD):
            # pktmon annonce de l'Ethernet mais donne, en Wi-Fi, la trame 802.11 brute :
            # en-tête 802.11 puis LLC/SNAP (AA AA 03 00 00 00) et le type.
            snap = trame.find(b"\xaa\xaa\x03\x00\x00\x00", 0, 48)
            if snap < 0 or len(trame) < snap + 8:
                return None
            eth = struct.unpack_from(">H", trame, snap + 6)[0]
            p = snap + 8
            if eth not in (0x0800, 0x86DD):
                return None
    elif lien not in (101, 228, 229):  # IP brut
        return None
    if len(trame) < p + 1:
        return None
    version = trame[p] >> 4
    if version == 4 and len(trame) >= p + 20:
        ihl = (trame[p] & 0x0F) * 4
        proto = trame[p + 9]
        src = str(ipaddress.IPv4Address(trame[p + 12:p + 16]))
        dst = str(ipaddress.IPv4Address(trame[p + 16:p + 20]))
        q = p + ihl
    elif version == 6 and len(trame) >= p + 40:
        proto = trame[p + 6]
        src = str(ipaddress.IPv6Address(trame[p + 8:p + 24]))
        dst = str(ipaddress.IPv6Address(trame[p + 24:p + 40]))
        q = p + 40
    else:
        return None
    sport = dport = 0
    charge = b""
    if proto in (6, 17) and len(trame) >= q + 4:
        sport, dport = struct.unpack_from(">HH", trame, q)
        if proto == 17:
            charge = trame[q + 8:]
        elif len(trame) >= q + 13:
            charge = trame[q + ((trame[q + 12] >> 4) * 4):]
    return src, dst, proto, sport, dport, charge


def nom_dns_encode(nom: str) -> bytes:
    return b"".join(bytes([len(m)]) + m.encode("ascii", "ignore") for m in nom.split(".") if m)


def filtrer_capture(dossier: Path, paires: set, noms: set, sortie: Path):
    """Garde les paquets d'une paire (adresse distante, port local) des programmes suivis, et leurs DNS.

    L'adresse seule ne suffit pas : un service comme sentry.io sert tous les logiciels du PC à la même
    adresse ; le port local, lui, est celui de la connexion du programme suivi."""
    fichiers = sorted(dossier.glob("paquets*.pcapng"))
    gardes = 0
    total = 0
    encodes = [nom_dns_encode(n) for n in noms if n]
    with sortie.open("wb") as out:
        premier = True
        for f in fichiers:
            liens = []
            for type_bloc, bloc, b in blocs_pcapng(f):
                if type_bloc == 0x0A0D0D0A:
                    liens = []
                    if premier:
                        out.write(bloc)
                        premier = False
                    continue
                if type_bloc == 1:  # description d'interface
                    liens.append(struct.unpack_from(b + "H", bloc, 8)[0])
                    out.write(bloc)
                    continue
                if type_bloc != 6:  # ni paquet : statistiques, commentaires, noms…
                    continue
                total += 1
                iface, _, _, capt = struct.unpack_from(b + "IIII", bloc, 8)
                trame = bloc[28:28 + capt]
                lien = liens[iface] if iface < len(liens) else 1
                a = adresses_paquet(trame, lien)
                if not a:
                    continue
                src, dst, proto, sport, dport, charge = a
                garder = (dst, sport) in paires or (src, dport) in paires
                if not garder and proto == 17 and 53 in (sport, dport):
                    bas = charge.lower()
                    garder = any(e and e in bas for e in encodes)
                if garder:
                    out.write(bloc)
                    gardes += 1
    return total, gardes


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("--dossier", required=True)
    ap.add_argument("--racines", nargs="*", default=["E:\\"])
    ap.add_argument("--sortie", help="où écrire le résumé (par défaut : le dossier de la séance)")
    a = ap.parse_args()
    dossier = Path(a.dossier)
    sortie = Path(a.sortie) if a.sortie else dossier

    def fichier(nom):  # lecteurs.json, seance.json... : dans la séance, sinon à côté du résumé
        return dossier / nom if (dossier / nom).exists() else sortie / nom
    racines = [r.lower() for r in a.racines]

    lecteurs = {}
    if fichier("lecteurs.json").exists():
        lecteurs = json.loads(fichier("lecteurs.json").read_text(encoding="utf-8-sig"))

    programmes = {}
    for nom_fichier in ("programmes-debut.json", "programmes-vus.json"):
        for p in lire_json(dossier / nom_fichier):
            programmes.setdefault(int(p["pid"]), {"nom": p.get("nom") or "", "chemin": p.get("chemin") or "",
                                                  "parent": int(p.get("parent") or 0)})

    def du_projet(pid, profondeur=0):
        p = programmes.get(pid)
        if not p or profondeur > 20:
            return False
        chemin = (p.get("chemin") or "").lower()
        if any(chemin.startswith(r) for r in racines) or (p.get("nom") or "").lower() in NOMS_SURVEILLES:
            return True
        return du_projet(p.get("parent", 0), profondeur + 1)

    flux, nom_de_ip, noms_par_pid = lire_trace(dossier / "etw.xml", lecteurs, programmes, du_projet)
    suivis = {pid for pid in programmes if du_projet(pid)}

    resume = []
    for (pid, proto, ip, port), f in sorted(flux.items(), key=lambda x: (x[0][0], genre_adresse(x[0][2]), x[0][2])):
        p = programmes.get(pid, {})
        resume.append({"pid": pid, "programme": p.get("nom", "?"), "chemin": p.get("chemin", ""),
                       "protocole": proto, "adresse": ip, "port": port, "genre": genre_adresse(ip),
                       "noms": sorted(nom_de_ip.get(ip, [])), **f, "ports_locaux": sorted(f["ports_locaux"])})

    paires = {(r["adresse"], p) for r in resume if r["genre"] == "Internet" for p in r["ports_locaux"]}
    noms_suivis = set().union(*noms_par_pid.values()) if noms_par_pid else set()
    total, gardes = filtrer_capture(dossier, paires, noms_suivis, sortie / "capture-filtree.pcapng")

    seance = {}
    if fichier("seance.json").exists():
        seance = json.loads(fichier("seance.json").read_text(encoding="utf-8-sig"))
    (sortie / "resume.json").write_text(json.dumps(
        {"seance": seance, "programmes_suivis": {str(pid): programmes[pid] for pid in sorted(suivis)},
         "flux": resume, "dns": {str(k): sorted(v) for k, v in noms_par_pid.items()},
         "paquets": {"captures": total, "gardes": gardes}}, ensure_ascii=False, indent=1), encoding="utf-8")

    lignes = [f"# Séance du {seance.get('debut', '?')[:19].replace('T', ' ')} ({seance.get('duree_s', '?')} s)", ""]
    lignes.append(f"Programmes du projet vus : {len(suivis)} · paquets capturés : {total} · gardés dans "
                  f"capture-filtree.pcapng : {gardes}")
    lignes.append("")
    sortants = [r for r in resume if r["genre"] == "Internet"]
    lignes.append(f"## Vers Internet : {len(sortants)} destination(s)")
    lignes.append("")
    if sortants:
        lignes.append("| Programme | Adresse | Nom (DNS) | Port | Connexions | Envoyé (o) | Reçu (o) | Première fois |")
        lignes.append("|---|---|---|---|---|---|---|---|")
        for r in sortants:
            lignes.append(f"| {r['programme']} ({r['pid']}) | {r['adresse']} | {', '.join(r['noms']) or '?'} | "
                          f"{r['protocole']} {r['port']} | {r['connexions']} | {r['envoye']} | {r['recu']} | "
                          f"{r['premier'][11:23]} |")
    else:
        lignes.append("Aucune : rien n'est sorti du PC depuis les programmes du projet.")
    lignes.append("")
    lignes.append("## Noms DNS demandés par les programmes du projet")
    lignes.append("")
    if noms_par_pid:
        for pid, noms in sorted(noms_par_pid.items()):
            lignes.append(f"- {programmes.get(pid, {}).get('nom', '?')} ({pid}) : {', '.join(sorted(noms))}")
    else:
        lignes.append("Aucun.")
    lignes.append("")
    lignes.append("## Réseau de la maison et local (pour mémoire)")
    lignes.append("")
    vus = defaultdict(set)
    for r in resume:
        if r["genre"] != "Internet":
            vus[f"{r['programme']} ({r['pid']})"].add(f"{r['protocole']} {r['adresse']}:{r['port']}")
    for prog, adresses in sorted(vus.items()):
        lignes.append(f"- {prog} : {', '.join(sorted(adresses)[:12])}" + (" …" if len(adresses) > 12 else ""))
    lignes.append("")
    lignes.append("## Programmes du projet")
    lignes.append("")
    for pid in sorted(suivis):
        p = programmes[pid]
        lignes.append(f"- {pid} · {p.get('nom')} · {p.get('chemin')} (parent {p.get('parent')})")
    (sortie / "RESUME.md").write_text("\n".join(lignes) + "\n", encoding="utf-8")
    print("\n".join(lignes[:12 + len(sortants)]))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
