"""Relevé SANS droits administrateur (copie du 23/11/2026 de D0-05, élargie à dotnet et testhost : compilations et tests) des connexions des programmes du projet (étape D0-05).

Complète la capture pktmon (outils\\zero-ankama\\surveiller.ps1, qui demande l'administrateur) : toutes
les 20 ms, lit la table des connexions TCP de Windows (IPv4 et IPv6, avec le programme de chacune)
et note toute connexion d'un programme du projet (lancé depuis E:\\, plus crashpad_handler et
UnityCrashHandler64) vers une adresse qui n'est pas ce PC. Note aussi, avant et après, les noms
du cache DNS de Windows qui parlent d'Ankama, de Sentry, de MelonLoader ou d'Unity.

Limites : une connexion plus courte que 20 ms peut échapper au relevé ; l'UDP n'a pas d'adresse
distante dans ces tables (le DNS passe par le service de Windows, d'où le relevé du cache).

Usage : veille_connexions.py <dossier de sortie>   (s'arrête quand <dossier>\\STOP apparaît)
"""
import ctypes
import ctypes.wintypes as w
import datetime
import ipaddress
import json
import socket
import struct
import subprocess
import sys
import time
from pathlib import Path

ip = ctypes.WinDLL("iphlpapi")
k32 = ctypes.WinDLL("kernel32")
AF_INET, AF_INET6, TCP_TABLE_OWNER_PID_ALL = 2, 23, 5
ETATS = {1: "CLOSED", 2: "LISTEN", 3: "SYN_SENT", 4: "SYN_RCVD", 5: "ESTABLISHED", 6: "FIN_WAIT1", 7: "FIN_WAIT2",
         8: "CLOSE_WAIT", 9: "CLOSING", 10: "LAST_ACK", 11: "TIME_WAIT", 12: "DELETE_TCB"}
MOTS = ("ankama", "sentry", "melonloader", "unity3d", "unity.com", "zendesk")


def table(famille):
    taille = w.DWORD(0)
    ip.GetExtendedTcpTable(None, ctypes.byref(taille), False, famille, TCP_TABLE_OWNER_PID_ALL, 0)
    tampon = ctypes.create_string_buffer(taille.value + 4096)
    if ip.GetExtendedTcpTable(tampon, ctypes.byref(taille), False, famille, TCP_TABLE_OWNER_PID_ALL, 0) != 0:
        return []
    brut = tampon.raw
    n = struct.unpack_from("<I", brut, 0)[0]
    lignes = []
    if famille == AF_INET:
        for i in range(n):
            etat, la, lp, ra, rp, pid = struct.unpack_from("<I4sI4sII", brut, 4 + i * 24)
            lignes.append((pid, ETATS.get(etat, str(etat)), socket.inet_ntop(socket.AF_INET, ra), socket.ntohs(rp & 0xFFFF)))
    else:
        for i in range(n):
            o = 4 + i * 56
            ra = brut[o + 24:o + 40]
            rp, etat, pid = struct.unpack_from("<III", brut, o + 44)
            lignes.append((pid, ETATS.get(etat, str(etat)), socket.inet_ntop(socket.AF_INET6, ra), socket.ntohs(rp & 0xFFFF)))
    return lignes


_noms = {}


def programme(pid):
    if pid in _noms:
        return _noms[pid]
    chemin = ""
    h = k32.OpenProcess(0x1000, False, pid)
    if h:
        tampon = ctypes.create_unicode_buffer(1024)
        taille = w.DWORD(1024)
        if k32.QueryFullProcessImageNameW(h, 0, tampon, ctypes.byref(taille)):
            chemin = tampon.value
        k32.CloseHandle(h)
    _noms[pid] = chemin
    return chemin


def du_projet(chemin):
    c = chemin.lower()
    return c.startswith("e:\\") or c.endswith(("crashpad_handler.exe", "unitycrashhandler64.exe", "\\dotnet\\dotnet.exe", "testhost.exe"))  # 23/11 : compilations et tests aussi


def local(adresse):
    a = ipaddress.ip_address(adresse)
    return a.is_loopback or a.is_unspecified or a.is_private or a.is_link_local


def cache_dns():
    sortie = subprocess.run(["powershell", "-NoProfile", "-Command",
                             "Get-DnsClientCache | ForEach-Object { $_.Entry } | Sort-Object -Unique"],
                            capture_output=True, text=True, stdin=subprocess.DEVNULL).stdout
    return sorted({n.strip().lower() for n in sortie.splitlines() if any(m in n.lower() for m in MOTS)})


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    dossier = Path(sys.argv[1])
    dossier.mkdir(parents=True, exist_ok=True)
    stop = dossier / "STOP"
    debut = datetime.datetime.now()
    dns_avant = cache_dns()
    vus, dehors, programmes, tours = {}, [], {}, 0
    while not stop.exists():
        tours += 1
        for famille in (AF_INET, AF_INET6):
            for pid, etat, adresse, port in table(famille):
                if pid == 0 or etat == "LISTEN":
                    continue
                chemin = programme(pid)
                if not du_projet(chemin):
                    continue
                programmes[pid] = chemin
                cle = (pid, adresse, port)
                if cle in vus:
                    continue
                vus[cle] = etat
                ligne = {"heure": datetime.datetime.now().strftime("%H:%M:%S.%f")[:-3], "pid": pid,
                         "programme": chemin, "distant": f"{adresse}:{port}", "etat": etat}
                if not local(adresse):
                    dehors.append(ligne)
                    print("HORS DU PC :", ligne, flush=True)
        time.sleep(0.02)
    dns_apres = cache_dns()
    rendu = {"debut": debut.isoformat(timespec="seconds"), "fin": datetime.datetime.now().isoformat(timespec="seconds"),
             "releves": tours, "programmes_du_projet": programmes,
             "connexions_vues": [{"pid": p, "distant": f"{a}:{po}", "etat": e} for (p, a, po), e in vus.items()],
             "connexions_hors_du_pc": dehors, "dns_avant": dns_avant, "dns_apres": dns_apres,
             "dns_nouveaux": sorted(set(dns_apres) - set(dns_avant))}
    (dossier / "connexions.json").write_text(json.dumps(rendu, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{tours} relevés, {len(vus)} connexions du projet, {len(dehors)} hors du PC ; "
          f"DNS nouveaux (Ankama, Sentry...) : {rendu['dns_nouveaux'] or 'aucun'}", flush=True)


if __name__ == "__main__":
    main()
