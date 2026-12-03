"""Ce qui se voit à l'écran (étape D1a-78) : le bot demande au mod du jeu l'état des fenêtres ouvertes et juge
l'attendu « ecran » des fiches de cas ; en secours, il lit le texte de l'image du jeu (OCR de Windows).

- Le mod (patch AstresangFix\\Astresang\\EtatFenetres.cs) lit `<copie du jeu>\\UserData\\Astresang\\ecran\\demande.json`
  et répond `releve-<id>.json` (fenêtres, éléments : nom, genre, texte, place, visible, actif, parents) ; il écrit
  aussi une ligne « [Astresang] EtatFenetres : demande <id> : … » dans le journal du jeu (MelonLoader\\Latest.log).
- Attendu `ecran` et gestes `ecran`, `ecran-verifier` : format dans cas\\SCHEMA.md (« Attendu ecran »).
- Réglages : clé `ecran` de reglages.json ; textes : `ecran.*` de textes.json ; le code garde ses valeurs de repli.

Branché sur la campagne par `campagne.GESTES` et `campagne.verifier` (une ligne chacun).
"""
import asyncio
import json
import re
import shutil
import subprocess
import time
from pathlib import Path

from config import R, T, ICI

C = None          # le module campagne (verdicts, EchecGeste), donné par gestes()
_compteur = [0]


def E(cle, repli):
    return R("ecran." + cle, repli)


def X(cle, repli, **v):
    return T("ecran." + cle, repli, **v)


# ─── la demande au mod ────────────────────────────────────────────────────────────────

def dossier(bot):
    """D1a-79 : un sous-dossier par bot (son nom, donné au jeu avec le titre de la fenêtre) quand plusieurs jeux partent
    de la même copie : le mod (réglage DossierParCopie) lit alors <dossier>\\<nom du bot>\\demande.json."""
    d = Path(bot.client) / "UserData" / E("dossier", "Astresang/ecran")
    nom = getattr(bot, "nom", None)
    if nom and E("dossier_par_bot", True) and R("jeu.titre.actif", True) and R("jeu.titre.variable", "ASTRESANG_TITRE_COPIE"):
        d = d / re.sub(r'[<>:"/\\|?*]', "_", R("jeu.titre.copie", "{nom}").format(nom=nom))
    return d


def journal_du_jeu(bot):
    return Path(bot.client) / E("journal_du_jeu", "MelonLoader/Latest.log")


def nouvel_id():
    _compteur[0] += 1
    return int(time.time() * 1000) * 10 + (_compteur[0] % 10)


async def demander(bot, fenetres=None, capture=False, fermer=None):
    """Un relevé des fenêtres ouvertes (dict), ou None si le mod ne répond pas (mod muet).
    fermer = noms de fenêtres que le mod cache d'abord (D1a-79 : la montée de niveau devant le chat, avant l'OCR)."""
    if getattr(bot, "moteur", "avec-jeu") != "avec-jeu" or not getattr(bot, "client", None):
        return None
    d = dossier(bot)
    d.mkdir(parents=True, exist_ok=True)
    ident = nouvel_id()
    demande = {"id": ident, "fenetres": fenetres, "capture": bool(capture)}
    if fermer:
        demande["fermer"] = list(fermer)
    tmp = d / "demande.json.tmp"
    tmp.write_text(json.dumps(demande), "utf-8")
    tmp.replace(d / "demande.json")
    reponse = d / f"releve-{ident}.json"
    fin = time.monotonic() + E("reponse_s", 5)
    while time.monotonic() < fin:
        if reponse.exists():
            try:
                releve = json.loads(reponse.read_text("utf-8"))
            except (OSError, ValueError):
                await asyncio.sleep(0.05)
                continue
            releve["_fichier"] = str(reponse)
            if capture and releve.get("capture"):
                await attendre_fichier(Path(releve["capture"]))
            return releve
        await asyncio.sleep(E("pas_s", 0.1))
    bot.log("  " + X("muet_log", "écran : le mod n'a pas répondu à la demande {i} ({j})", i=ident, j=diagnostic(bot)))
    return None


async def attendre_fichier(f, delai=None):
    """Une capture d'Unity est écrite à la fin de l'image : attendre qu'elle existe et ne grandisse plus."""
    fin = time.monotonic() + (delai or E("capture_s", 4))
    taille = -1
    while time.monotonic() < fin:
        if f.exists():
            t = f.stat().st_size
            if t > 0 and t == taille:
                return True
            taille = t
        await asyncio.sleep(0.15)
    return f.exists()


def diagnostic(bot):
    """Pourquoi le mod se tait : il n'a pas le patch, ou il le dit dans le journal du jeu."""
    f = journal_du_jeu(bot)
    try:
        texte = f.read_text("utf-8", "replace")[-200000:]
    except OSError:
        return X("journal_absent", "journal du jeu absent")
    lignes = [l for l in texte.splitlines() if "EtatFenetres" in l]
    if not lignes:
        return X("sans_patch", "le mod du jeu n'a pas le patch EtatFenetres")
    return lignes[-1].strip()[-200:]


# ─── lire un relevé ───────────────────────────────────────────────────────────────────

def noms_de(fenetre):
    """Un alias (« inventaire ») ou un nom de classe -> les noms de classe du jeu."""
    if fenetre in (None, "", "*"):
        return None
    alias = E("alias", {}) or {}
    v = alias.get(str(fenetre).lower())
    if v is None:
        return [str(fenetre)]
    return v if isinstance(v, list) else [v]


def fenetres_ouvertes(releve, fenetre):
    noms = noms_de(fenetre)
    noms_bas = {n.lower() for n in noms} if noms else None
    return [f for f in (releve or {}).get("fenetres", [])
            if f.get("affichee") and (noms_bas is None or f.get("nom", "").lower() in noms_bas)]


def nom_va(motif, nom):
    motif = str(motif)
    if motif.endswith("*"):
        return nom.startswith(motif[:-1])
    return nom == motif


def elements(fens, a):
    """Les éléments visés : par nom (« * » en fin = commence par), dans un parent, visibles sauf `visible: false`."""
    voulu, dans = a.get("element"), a.get("dans")
    vis = a.get("visible")
    out = []
    for f in fens:
        for e in f.get("elements", []):
            if voulu is not None and not nom_va(voulu, e.get("nom", "")):
                continue
            if dans is not None and dans not in (e.get("parent") or "").split("/"):
                continue
            if vis is None and not e.get("visible", True):
                continue
            out.append(e)
    return out


def sans_balises(texte):
    """Le texte sans les balises de mise en forme du jeu (<color=…>, <b>…) : ce que le joueur lit."""
    return re.sub(E("balises", r"</?[a-zA-Z][^<>]*>"), "", texte)


def nombre_de(texte):
    if texte is None:
        return None
    t = re.sub(r"[\s\u00a0\u202f]", "", str(texte))
    m = re.search(r"-?\d+(?:[.,]\d+)?", t)
    if not m:
        return None
    v = m.group(0).replace(",", ".")
    return float(v) if "." in v else int(v)


def borne(valeur, regle):
    """{"egal": n, "min": a, "max": b} -> la valeur convient-elle ?"""
    if valeur is None:
        return False
    if "egal" in regle and float(valeur) != float(regle["egal"]):
        return False
    if "min" in regle and float(valeur) < float(regle["min"]):
        return False
    if "max" in regle and float(valeur) > float(regle["max"]):
        return False
    return True


CONTROLES = ("texte", "contient", "motif", "absent", "nombre", "compte", "visible", "actif")


def juger(releve, a):
    """(bon, détail) pour un attendu « ecran » sur un relevé du mod (sans OCR)."""
    fenetre = a.get("fenetre", "*")
    fens = fenetres_ouvertes(releve, fenetre)
    ouvertes = ", ".join(sorted({f.get("nom", "") for f in fenetres_ouvertes(releve, "*")})) or "—"
    if a.get("ouverte", True) is False:
        if fens:
            return False, X("ouverte_ko", "fenêtre {f} ouverte (attendue fermée)", f=fenetre)
        return True, X("fermee_ok", "fenêtre {f} fermée", f=fenetre)
    if not fens:
        return False, X("fenetre_absente", "fenêtre {f} pas ouverte (ouvertes : {o})", f=fenetre, o=ouvertes)
    if not any(k in a for k in CONTROLES) and "element" not in a:
        return True, X("fenetre_ok", "fenêtre {f} ouverte", f=fenetre)
    els = elements(fens, a)
    quoi = a.get("element") or fenetre
    if "compte" in a:
        n = len(els)
        if not borne(n, a["compte"]):
            return False, X("compte_ko", "écran {q} : {n} élément(s) ({r})", q=quoi, n=n, r=a["compte"])
    if a.get("element") is not None and not els and "compte" not in a:   # D1a-79 : compte {"egal": 0} = absent voulu
        return False, X("element_absent", "écran : élément {e} absent de {f}", e=a["element"], f=fenetre)
    textes = [sans_balises(e.get("texte") or "") for e in els]
    tout = "\n".join(t for t in textes if t)
    if "visible" in a:
        if not any(bool(e.get("visible")) == bool(a["visible"]) for e in els):
            return False, X("visible_ko", "écran {q} : visible ≠ {v}", q=quoi, v=a["visible"])
    if "actif" in a:
        if not any(bool(e.get("actif")) == bool(a["actif"]) for e in els):
            return False, X("actif_ko", "écran {q} : cliquable ≠ {v}", q=quoi, v=a["actif"])
    if "texte" in a:
        if not any(t.strip() == str(a["texte"]).strip() for t in textes):
            return False, X("texte_ko", "écran {q} : « {v} » au lieu de « {t} »", q=quoi, v=court(tout), t=a["texte"])
    if "contient" in a:
        if str(a["contient"]) not in tout:
            return False, X("contient_ko", "écran {q} : « {t} » absent (lu : « {v} »)", q=quoi, t=a["contient"], v=court(tout))
    if "motif" in a:
        if not re.search(a["motif"], tout):
            return False, X("motif_ko", "écran {q} : motif « {t} » absent (lu : « {v} »)", q=quoi, t=a["motif"], v=court(tout))
    if "absent" in a:
        vus = [m for m in a["absent"] if m in tout]
        if vus:
            return False, X("absent_ko", "écran {q} : « {t} » présent", q=quoi, t=" | ".join(vus))
    if "nombre" in a:
        valeurs = [nombre_de(t) for t in textes]
        if not any(borne(v, a["nombre"]) for v in valeurs if v is not None):
            lus = [v for v in valeurs if v is not None]
            return False, X("nombre_ko", "écran {q} : nombre {v} ({r} attendu)", q=quoi, v=lus[:5] or "—", r=a["nombre"])
    return True, X("ok", "écran {q} : bon", q=quoi)


def court(t, n=None):
    t = " ".join(str(t).split())
    n = n or E("detail_max", 120)
    return t if len(t) <= n else t[:n] + "…"


# ─── l'OCR de secours ─────────────────────────────────────────────────────────────────

def ocr(image, zone=None, contraste=1.0):
    """Le texte de l'image (OCR de Windows, par Windows PowerShell : sans fenêtre, sans rien installer) ;
    zone = [x, y, l, h] en pixels de l'image ; contraste > 1 : gris et contraste renforcé (texte pâle sous un voile).
    None si l'OCR n'a pas marché."""
    script = ICI / E("ocr.script", "ocr.ps1")
    commande = [E("ocr.powershell", r"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", str(script),
                "-Image", str(image), "-Langue", E("ocr.langue", "fr-FR")]
    if zone:
        commande += ["-Zone", ",".join(str(int(v)) for v in zone)]
    if contraste != 1.0:
        commande += ["-Contraste", str(contraste)]
    try:
        r = subprocess.run(commande, capture_output=True, timeout=E("ocr.delai_s", 30),
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    except (OSError, subprocess.TimeoutExpired):
        return None
    if r.returncode != 0:
        return None
    return r.stdout.decode("utf-8", "replace")


def zone_ocr(releve, fenetre, a=None):
    """La place de l'élément visé (`element`), sinon de la fenêtre, en pixels de la capture (le mod la donne en unités
    du panneau, avec son échelle) ; None = tout l'écran."""
    if a and a.get("element"):
        for f in fenetres_ouvertes(releve, fenetre):
            k = f.get("echelle") or 1
            for e in elements([f], a):
                r = e.get("rect")
                if r and r[2] > 0 and r[3] > 0:
                    m = E("ocr.marge_px", 6)
                    return [max(0, r[0] * k - m), max(0, r[1] * k - m), r[2] * k + 2 * m, r[3] * k + 2 * m]
    for f in fenetres_ouvertes(releve, fenetre):
        r, k = f.get("rect"), f.get("echelle") or 1
        if r and r[2] > 0 and r[3] > 0:
            return [r[0] * k, r[1] * k, r[2] * k, r[3] * k]
    return None


def juger_ocr(texte, a):
    tout = " ".join((texte or "").split())
    quoi = a.get("fenetre", "*")
    if "contient" in a and " ".join(str(a["contient"]).split()) not in tout:
        return False, X("ocr_contient_ko", "écran (OCR) {q} : « {t} » pas lu (lu : « {v} »)", q=quoi, t=a["contient"], v=court(tout))
    if "motif" in a and not re.search(a["motif"], tout):
        return False, X("ocr_motif_ko", "écran (OCR) {q} : motif « {t} » pas lu (lu : « {v} »)", q=quoi, t=a["motif"], v=court(tout))
    if "absent" in a:
        vus = [m for m in a["absent"] if m in tout]
        if vus:
            return False, X("ocr_absent_ko", "écran (OCR) {q} : « {t} » lu", q=quoi, t=" | ".join(vus))
    return True, X("ocr_ok", "écran (OCR) {q} : bon", q=quoi)


# ─── garder les preuves dans le rapport ───────────────────────────────────────────────

def garder(bot, ctx, releve, a):
    """Copie du relevé (et de la capture) dans journaux\\<jour>\\ecran\\ ; le chemin va dans le détail du cas."""
    if not releve:
        return None
    try:
        d = Path(getattr(bot, "journaux", ICI / "journaux")) / E("dossier_preuves", "ecran")
        d.mkdir(parents=True, exist_ok=True)
        n = len(ctx.setdefault("ecrans", [])) + 1
        base = f"ecran-{ctx.get('_cas_id', 'cas')}-{n}"
        src = Path(releve.get("_fichier", ""))
        garde = {"attendu": {k: v for k, v in a.items() if not k.startswith("_")}}
        if src.exists():
            shutil.copyfile(src, d / f"{base}.json")
            garde["releve"] = str(d / f"{base}.json")
        cap = Path(releve.get("capture") or "")
        if releve.get("capture") and cap.exists():
            shutil.copyfile(cap, d / f"{base}.png")
            garde["capture"] = str(d / f"{base}.png")
        ctx["ecrans"].append(garde)
        return garde
    except OSError:
        return None


# ─── l'attendu ────────────────────────────────────────────────────────────────────────

async def verifier(bot, a, ctx):
    """(bon, détail) ; le détail finit par « #bot » (mod muet, sans jeu) ou « #a-voir » (capture seule)."""
    if getattr(bot, "moteur", "avec-jeu") != "avec-jeu":
        return False, X("sans_jeu", "écran : pas de jeu (moteur {m})", m=getattr(bot, "moteur", "?")) + "#bot"
    source = a.get("source", "mod")
    capture = bool(a.get("capture")) or source == "ocr"
    fin = time.monotonic() + float(a.get("attente_s", E("attente_s", 3)))
    bon, detail, releve = False, "", None
    if source == "ocr":
        # D1a-79 : la fenêtre de montée de niveau (« NIVEAU 200 », donnée par la préparation) cache le chat : le mod la
        # ferme d'abord (fenêtres de ecran.fermer_avant_ocr, seulement celles qui sont ouvertes et pas celle visée)
        a_fermer = [n for n in (E("fermer_avant_ocr", ["LevelUp"]) or []) if n not in (noms_de(a.get("fenetre")) or [])]
        if a_fermer:
            avant = await demander(bot, None)
            ouvertes = [f.get("nom") for f in fenetres_ouvertes(avant, "*")] if avant else []
            a_fermer = [n for n in a_fermer if n in ouvertes]
            if a_fermer and await demander(bot, None, fermer=a_fermer) is not None:
                bot.log("  " + X("fermee_avant_ocr", "écran : fenêtre(s) {f} fermée(s) avant l'OCR", f=", ".join(a_fermer)))
                await asyncio.sleep(E("apres_fermer_s", 0.3))
    while True:
        releve = await demander(bot, None, capture=capture)
        if releve is None:
            return False, X("muet", "écran : le mod du jeu ne répond pas ({j})", j=diagnostic(bot)) + "#bot"
        if source == "ocr":
            image = releve.get("capture")
            if not image or not Path(image).exists():
                return False, X("ocr_sans_image", "écran (OCR) : pas de capture du jeu") + "#bot"
            zone = zone_ocr(releve, a.get("fenetre", "*"), a)
            lu = False
            for contraste in E("ocr.contrastes", [1.0, 2.0]):     # le premier qui convient
                texte = ocr(image, zone, float(contraste))
                if texte is None:
                    continue
                lu = True
                bon, detail = juger_ocr(texte, a)
                if bon:
                    break
            if not lu:
                return False, X("ocr_ko", "écran (OCR) : lecture impossible") + "#bot"
        else:
            bon, detail = juger(releve, a)
        if bon or time.monotonic() > fin:
            break
        await asyncio.sleep(E("relance_s", 0.5))
    garde = garder(bot, ctx, releve, a)
    if garde and garde.get("capture"):
        detail += X("capture_gardee", " (capture : {c})", c=Path(garde["capture"]).name)
    if bon and a.get("capture") and not any(k in a for k in CONTROLES) and "element" not in a:
        # capture seule : rien d'autre ne tranche, le responsable du projet regarde
        return False, X("a_regarder", "écran {f} : capture gardée, à regarder", f=a.get("fenetre", "*")) + \
            (f" ({Path(garde['capture']).name})" if garde and garde.get("capture") else "") + "#a-voir"
    return bon, detail


# ─── les gestes ───────────────────────────────────────────────────────────────────────

def attendu_du_geste(d):
    """« ecran-verifier fenetre=… nombre_egal=3 compte_min=1 visible=0 » -> un attendu « ecran »."""
    a = {"type": "ecran"}
    for k, v in d.items():
        m = re.fullmatch(r"(nombre|compte)_(egal|min|max)", k)
        if m:
            a.setdefault(m.group(1), {})[m.group(2)] = float(v) if "." in str(v) else int(v)
        elif k in ("ouverte", "visible", "actif", "capture"):
            a[k] = str(v).lower() in ("1", "true", "oui", "vrai")
        elif k == "absent":
            a[k] = [x for x in str(v).split("|") if x]
        elif k == "attente_s":
            a[k] = float(v)
        else:
            a[k] = v
    return a


async def g_ecran(bot, d, ctx):
    """Demande un relevé ; avec fenetre=, attend qu'elle soit ouverte (attendre= s)."""
    fenetre = d.get("fenetre")
    fin = time.monotonic() + float(d.get("attendre", E("attente_s", 3)))
    if d.get("fermer"):     # D1a-79 : « ecran fermer=LevelUp » : le mod cache ces fenêtres (noms ou alias, séparés par |)
        noms = [n for x in str(d["fermer"]).split("|") if x for n in (noms_de(x) or [])]
        if await demander(bot, None, fermer=noms) is None:
            raise C.EchecGeste(C.BOT, X("muet", "écran : le mod du jeu ne répond pas ({j})", j=diagnostic(bot)))
        await asyncio.sleep(E("apres_fermer_s", 0.3))
    while True:
        releve = await demander(bot, None)
        if releve is None:
            raise C.EchecGeste(C.BOT, X("muet", "écran : le mod du jeu ne répond pas ({j})", j=diagnostic(bot)))
        ctx["dernier_ecran"] = releve.get("_fichier")
        if not fenetre or fenetres_ouvertes(releve, fenetre):
            bot.log("  " + X("geste_ok", "écran : {n} fenêtre(s) ouverte(s) : {o}",
                             n=len(fenetres_ouvertes(releve, "*")),
                             o=", ".join(f.get("nom", "") for f in fenetres_ouvertes(releve, "*"))))
            return
        if time.monotonic() > fin:
            ouvertes = ", ".join(sorted({f.get("nom", "") for f in fenetres_ouvertes(releve, "*")})) or "—"
            raise C.EchecGeste(C.KO, X("fenetre_absente", "fenêtre {f} pas ouverte (ouvertes : {o})", f=fenetre, o=ouvertes))
        await asyncio.sleep(E("relance_s", 0.5))


async def g_ecran_verifier(bot, d, ctx):
    a = attendu_du_geste(d)
    bon, detail = await verifier(bot, a, ctx)
    if bon:
        bot.log("  " + detail)
        return
    v = a.get("si_echec", C.KO)
    if "#" in detail and detail.rsplit("#", 1)[1] in C.GRAVITE:
        detail, v = detail.rsplit("#", 1)
    raise C.EchecGeste(v, detail)


def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES ; « ecran-verifier » lit ses valeurs entre guillemets (shlex)."""
    global C
    C = campagne
    try:
        campagne._gp.AVEC_GUILLEMETS.update({"ecran", "ecran-verifier"})
    except AttributeError:
        pass
    return {"ecran": (g_ecran, "fenetre"), "ecran-verifier": (g_ecran_verifier, "fenetre")}
