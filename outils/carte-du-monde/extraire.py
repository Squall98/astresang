"""Extrait la carte du monde du client pour le panel (étape DP-25).

Usage (avec le Python qui a UnityPy, chemin dans reglages.json › python_unitypy) :
    <python_unitypy> extraire.py            tout : calage des mondes, noms, tuiles de chaque échelle
    <python_unitypy> extraire.py --verifier ne réécrit rien : compte les tuiles et contrôle leur taille

Écrit dans <sortie> (reglages.json) :
    mondes.json                     les mondes, leur calage (origine, taille d'une carte en pixels) et leurs échelles
    tuiles/<monde>/<echelle>/<n>.jpg les tuiles (1024 px), numérotées ligne par ligne depuis 1
    rapport.json                    combien de tuiles, de quelle taille, ce qui manque

Lecture seule sur le client. Le contenu extrait est celui d'Ankama : jamais dans git, jamais publié.
"""
import json
import os
import sys
import time
import warnings

ICI = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, ICI)
import catalogue  # noqa: E402


def reglages():
    with open(os.path.join(ICI, "reglages.json"), encoding="utf-8") as f:
        r = json.load(f)
    r.setdefault("client", r"Cliente 3.6.10.11\Dofus_Data\StreamingAssets\Content")
    r.setdefault("sortie", "sortie")
    r.setdefault("langue", "fr")
    r.setdefault("echelles", [])
    r.setdefault("taille_tuile", 1024)
    r.setdefault("qualite_jpeg", 85)
    r.setdefault("version_unity_repli", "6000.3.16f1")
    if not os.path.isabs(r["sortie"]):
        r["sortie"] = os.path.join(ICI, r["sortie"])
    return r


def unitypy(r):
    warnings.filterwarnings("ignore")
    import UnityPy
    UnityPy.config.FALLBACK_UNITY_VERSION = r["version_unity_repli"]
    try:
        from UnityPy.helpers import TypeTreeHelper
        TypeTreeHelper.read_typetree_boost = False
    except Exception:
        pass
    return UnityPy


def mondes_du_client(UnityPy, r):
    env = UnityPy.load(os.path.join(r["client"], "Data", "data_assets_worldmapsdataroot.asset.bundle"))
    for o in env.objects:
        if o.type.name == "MonoBehaviour":
            tt = o.read_typetree()
            if tt.get("m_Name") == "WorldMapsDataRoot":
                return [ref["data"] for ref in tt["references"]["RefIds"] if ref["type"]["class"] == "WorldMapData"]
    raise SystemExit("WorldMapsDataRoot introuvable dans le client")


def principal():
    verifier = "--verifier" in sys.argv
    r = reglages()
    UnityPy = unitypy(r)
    t0 = time.time()
    dossier_wm = os.path.join(r["client"], "Picto", "Worldmaps")
    with open(os.path.join(dossier_wm, "catalog_1.0.bin"), "rb") as f:
        tuiles, rates = catalogue.cles_du_catalogue(f.read())
    textes = b""
    chemin_textes = os.path.join(r["client"], "I18n", r["langue"] + ".bin")
    if os.path.exists(chemin_textes):
        with open(chemin_textes, "rb") as f:
            textes = f.read()

    mondes = mondes_du_client(UnityPy, r)
    echelles_cat = {}
    for (m, e, n) in tuiles.values():
        echelles_cat.setdefault(m, set()).add(e)
    garder = set(map(str, r["echelles"]))

    sortie = r["sortie"]
    rapport = {"tuiles_catalogue": len(tuiles), "cles_illisibles": len(rates), "ecrites": 0, "deja_la": 0,
               "taille_fausse": [], "absentes": [], "mondes": 0}
    liste = []
    for d in sorted(mondes, key=lambda d: d["id"]):
        echs = sorted(echelles_cat.get(d["id"], ()), key=float)
        if garder:
            echs = [e for e in echs if e in garder]
        infos = []
        for e in echs:
            col, lig, lp, hp = catalogue.disposition(d["totalWidth"], d["totalHeight"], e, r["taille_tuile"])
            infos.append({"echelle": e, "colonnes": col, "lignes": lig, "largeur": lp, "hauteur": hp})
        nom = catalogue.texte_client(textes, d.get("nameId", 0)) if textes else ""
        liste.append({
            "id": d["id"], "nom": nom or f"Monde {d['id']}", "cleNom": d.get("nameId", 0),
            "origineX": d["origineX"], "origineY": d["origineY"],
            "largeurCarte": round(d["mapWidth"], 4), "hauteurCarte": round(d["mapHeight"], 4),
            "largeur": d["totalWidth"], "hauteur": d["totalHeight"],
            "echelleDepart": round(d.get("startScale", 1.0), 4), "visible": bool(d.get("visibleOnMap", 1)),
            "tuile": r["taille_tuile"], "echelles": infos,
        })
    rapport["mondes"] = len(liste)

    # Les tuiles : le bundle (≈ 545 Mo) se lit une fois ; chaque GUID est un chemin de m_Container.
    env = UnityPy.load(os.path.join(dossier_wm, "worldmap_assets_.bundle"))
    ab = next(o for o in env.objects if o.type.name == "AssetBundle").read()
    par_monde = {m["id"]: m for m in liste}
    vues = set()
    for chemin, info in ab.m_Container:
        if chemin not in tuiles or chemin in vues:
            continue
        m, e, n = tuiles[chemin]
        monde = par_monde.get(m)
        disp = next((x for x in monde["echelles"] if x["echelle"] == e), None) if monde else None
        if disp is None:
            continue
        obj = info.asset.deref()
        if obj.type.name != "Texture2D":
            continue
        vues.add(chemin)
        tex = obj.read()
        attendu = catalogue.taille_attendue(n, disp["colonnes"], disp["lignes"], disp["largeur"], disp["hauteur"], r["taille_tuile"])
        if not catalogue.taille_conforme(attendu, (tex.m_Width, tex.m_Height)):
            rapport["taille_fausse"].append([m, e, n, tex.m_Width, tex.m_Height, attendu])
        dest = os.path.join(sortie, "tuiles", str(m), e, f"{n}.jpg")
        if os.path.exists(dest):
            rapport["deja_la"] += 1
            continue
        if verifier:
            rapport["absentes"].append([m, e, n])
            continue
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        tex.image.convert("RGB").save(dest, "JPEG", quality=r["qualite_jpeg"])
        rapport["ecrites"] += 1
    attendues = sum(x["colonnes"] * x["lignes"] for m in liste for x in m["echelles"])
    rapport["tuiles_attendues"] = attendues
    rapport["tuiles_vues"] = len(vues)
    rapport["secondes"] = round(time.time() - t0, 1)

    if not verifier:
        os.makedirs(sortie, exist_ok=True)
        with open(os.path.join(sortie, "mondes.json"), "w", encoding="utf-8") as f:
            json.dump({"version": 1, "source": "client 3.6.10.11 (Picto/Worldmaps, WorldMapsDataRoot)",
                       "formule": "pixel = origine + coordonnée × taille d'une carte, à l'échelle 1",
                       "mondes": liste}, f, ensure_ascii=False, indent=1)
        with open(os.path.join(sortie, "rapport.json"), "w", encoding="utf-8") as f:
            json.dump(rapport, f, ensure_ascii=False, indent=1)
    print(json.dumps({k: (v if not isinstance(v, list) else len(v)) for k, v in rapport.items()}, ensure_ascii=False))
    return 0 if not rapport["taille_fausse"] and rapport["tuiles_vues"] == attendues else 1


if __name__ == "__main__":
    sys.exit(principal())
