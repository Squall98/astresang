"""Donne un ordre au bot par sa porte de contrôle et affiche la réponse.

    python ordre.py "portes zone=445 n=20"
    python ordre.py attendre          (bloque jusqu'à la fin du scénario en cours)
    python ordre.py etat
    python ordre.py --port 5690 quitter
    python ordre.py --bot D1a-42b etat   (le bot de cet atelier : journaux/ports-D1a-42b.json)
    python ordre.py --bot D1a-55 "campagne portes zone=95"   puis   python ordre.py --bot D1a-55 attendre
                                         (à la fin d'une campagne : son résumé, 20 lignes au plus ; --json : tout)

Sans --port ni --bot : le bot qui tourne (journaux/ports-<nom>.json dont le processus est vivant) ;
s'il y en a plusieurs, ordre.py refuse et demande --bot <atelier> (ou --port).
"""
import json
import socket
import sys
from pathlib import Path

ICI = Path(__file__).resolve().parent


def vivant(pid):
    """Le processus du bot tourne-t-il encore ? (Windows : OpenProcess + GetExitCodeProcess)"""
    import ctypes
    k = ctypes.windll.kernel32
    h = k.OpenProcess(0x1000, False, int(pid))      # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return False
    code = ctypes.c_ulong()
    ok = k.GetExitCodeProcess(h, ctypes.byref(code))
    k.CloseHandle(h)
    return bool(ok) and code.value == 259           # STILL_ACTIVE


def port_du_dernier_bot():
    fichiers = sorted((ICI / "journaux").glob("ports-*.json"), key=lambda f: f.stat().st_mtime)
    if not fichiers:
        sys.exit("Aucun bot démarré (journaux/ports-*.json absent) : donne --port.")
    actifs = []
    for f in fichiers:
        try:
            d = json.loads(f.read_text("utf-8"))
            if vivant(d.get("pid", 0)):
                actifs.append((f.stem[len("ports-"):], d))
        except (ValueError, OSError):
            pass
    if len(actifs) > 1:
        # Plusieurs étapes font tourner un bot : deviner enverrait l'ordre chez une autre (vu le 29/10).
        sys.exit("Plusieurs bots tournent (" + ", ".join(n for n, _ in actifs) + ") : donne --bot <atelier> ou --port.")
    if actifs:
        return actifs[0][1]["controle"]
    return json.loads(fichiers[-1].read_text("utf-8"))["controle"]


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    args = sys.argv[1:]
    brut = "--json" in args               # --json : la réponse entière, même à la fin d'une campagne
    args = [a for a in args if a != "--json"]
    port = None
    if len(args) >= 2 and args[0] == "--port":
        port, args = int(args[1]), args[2:]
    elif len(args) >= 2 and args[0] == "--bot":
        f = ICI / "journaux" / f"ports-{args[1]}.json"
        if not f.exists():
            sys.exit(f"Pas de bot « {args[1]} » ({f.name} absent).")
        port, args = json.loads(f.read_text("utf-8"))["controle"], args[2:]
    if not args:
        sys.exit(__doc__)
    port = port or port_du_dernier_bot()
    with socket.create_connection(("127.0.0.1", port), timeout=5) as s:
        s.settimeout(None)
        s.sendall((" ".join(args) + "\n").encode("utf-8"))
        rep = b""
        while not rep.endswith(b"\n"):
            bloc = s.recv(65536)
            if not bloc:
                break
            rep += bloc
    reponse = json.loads(rep.decode("utf-8"))
    # D1a-55 : la fin d'une campagne rend son résumé (20 lignes au plus), seul texte à lire
    fini = reponse.get("fini") if isinstance(reponse, dict) else None
    if isinstance(fini, dict) and fini.get("resume") and not brut:
        print(fini["resume"])
        return
    print(json.dumps(reponse, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    main()
