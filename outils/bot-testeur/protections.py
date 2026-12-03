"""Les protections du jeu que le bot passe comme un joueur (étape D1a-89, lot J20) : il n'en coupe aucune.

- **Code PIN** (DL-14, docs\\pin.md) : quand le serveur ouvre la fenêtre du code (`kia`) en disant qu'il s'agit du PIN, le
  bot tape le sien (`khw` pour entrer, `izq` pour choisir, deux fois), comme le jeu. Le PIN d'essai d'un compte d'une
  copie se calcule (atelier, compte) : il n'est ni écrit, ni dit. Un PIN refusé n'est jamais retenté (trois faux =
  gel). Après « vous pouvez refaire votre action », la campagne refait le geste une fois, comme le joueur.
- **Agression** (D1b-34) : le bot voit l'alerte (`hpk`) ; au début d'un cas, s'il est visé, il s'en va avant l'attaque (un
  compte du staff vers la carte du cas, un joueur en marchant hors du champ de vision). Pendant les gestes d'un cas, il
  laisse le serveur attaquer : c'est peut-être ce que le cas prouve.

Réglages : reglages.json, `protections.*`. Textes : textes.json, `protections.*`.
"""
import asyncio
import hashlib
import time

import carte
import proto
from config import R, T


def _etat(bot):
    e = getattr(bot, "etat_protections", None)
    if e is None or "repondu" not in e:      # un état d'avant un « recharger » est refait
        e = bot.etat_protections = {"pin_dit": 0.0, "pin_tache": None, "pin_refuse": False, "refaire": 0, "menace": None,
                                    "attend_reponse": False, "repondu": 0.0}
    return e


def code_de_test(bot):
    """Le PIN d'essai de ce compte dans cette copie : calculé, à la forme du serveur (ni pareils, ni une suite)."""
    n = int(R("protections.pin.chiffres", 6))
    graine = f"{bot.atelier}|{bot.compte_id}".lower()
    for k in range(1000):
        code = "".join(str(int(x, 16) % 10) for x in hashlib.sha256(f"{graine}|{k}".encode()).hexdigest()[:n])
        ecarts = {int(b) - int(a) for a, b in zip(code, code[1:])}
        if ecarts not in ({0}, {1}, {-1}):
            return code
    raise RuntimeError("pas de PIN d'essai")


def recevoir(bot, op, c):
    """Appelé pour chaque message du serveur (bot.du_serveur)."""
    e = _etat(bot)
    if op == "lqn":
        textes = " | ".join(bot._textes(c))
        if R("protections.pin.motif", "code PIN").lower() in textes.lower():
            e["pin_dit"] = time.monotonic()
            if R("protections.pin.motif_refaire", "refaire votre action") in textes:
                e["refaire"] += 1
    elif op == "kia" and R("protections.pin.repondre", True):
        if e["pin_tache"] and not e["pin_tache"].done():
            e["pin_tache"].cancel()
        e["pin_tache"] = asyncio.ensure_future(repondre(bot, proto.premier(c, 1, 0, 0)))
    elif op == "khu" and e["attend_reponse"]:
        e["attend_reponse"] = False
        e["repondu"] = time.monotonic()
        if proto.premier(c, 2, 0, 0):
            e["pin_refuse"] = True      # jamais un second essai : trois PIN faux gèlent le compte
            bot.log("  " + T("protections.pin_refuse", "code PIN : refusé (un autre PIN est posé sur ce compte de la "
                             "copie) ; le bot n'essaie plus"))
    elif op == "hpk":
        # f1 le groupe, f3 le personnage visé (Agression.OpAlerte)
        if proto.signe(proto.premier(c, 3, 0, 0)) == bot.perso:
            e["menace"] = proto.signe(proto.premier(c, 1, 0, 0))
    elif op in ("hpl", "jru", "kmp"):
        e["menace"] = None


async def repondre(bot, mode):
    e = _etat(bot)
    fin = time.monotonic() + float(R("protections.pin.annonce_s", 3))
    recent = float(R("protections.pin.annonce_avant_s", 3))
    while time.monotonic() - e["pin_dit"] > recent:     # sans annonce du PIN : un code de maison ou de coffre, pas à nous
        if time.monotonic() > fin:
            return
        await asyncio.sleep(R("pauses.protections.repondre_1", 0.1))
    if e["pin_refuse"]:
        return
    await asyncio.sleep(float(R("protections.pin.saisie_s", 1.0)))
    op = R("protections.pin.op_entrer", "khw") if mode else R("protections.pin.op_choisir", "izq")
    e["attend_reponse"] = True
    bot.log("  " + (T("protections.pin_tape", "code PIN demandé : le bot tape le PIN d'essai du compte") if mode
                    else T("protections.pin_choisi", "code PIN à choisir : le bot tape le PIN d'essai du compte")))
    await bot.envoyer(op, proto.Pb().octets(1, code_de_test(bot)).fin())


def repere(bot):
    """À prendre avant un geste, pour `a_refaire` après."""
    return _etat(bot)["refaire"]


async def a_refaire(bot, avant):
    """Vrai : pendant ce geste le serveur a demandé le PIN, le bot l'a tapé, et le geste est à refaire."""
    e = _etat(bot)
    fin = time.monotonic() + float(R("protections.pin.attente_s", 12))
    while time.monotonic() < fin:
        t = e["pin_tache"]
        if e["refaire"] != avant:
            await asyncio.sleep(float(R("protections.pin.avant_refaire_s", 1.0)))
            return True
        if e["pin_refuse"] or t is None or (t.done() and not e["attend_reponse"]
                                            and time.monotonic() - max(e["pin_dit"], e["repondu"]) > 1.5):
            return False
        await asyncio.sleep(R("pauses.protections.a_refaire_1", 0.1))
    return False


def menace(bot):
    return _etat(bot)["menace"]


async def s_eloigner(bot, vers=None, staff=True):
    """Visé par un groupe agressif : s'en aller avant son attaque. Vrai : parti."""
    groupe = menace(bot)
    if groupe is None or bot.combat.actif or not R("protections.agression.s_eloigner", True):
        return False
    if staff and vers and vers != bot.carte and await bot.aller(vers):
        bot.log("  " + T("protections.parti", "visé par un groupe agressif ({g}) : parti sur la carte {c}", g=groupe, c=vers))
        return True
    groupes = [bot.acteurs[g] for g in bot.groupes if bot.acteurs.get(g, -1) >= 0]
    if not groupes or bot.case < 0:
        return False
    sol = set(bot.monde.pisables.get(bot.carte, set())) - bot._cases_a_eviter()
    ecart = lambda c: min(abs(carte._POS[c][0] - carte._POS[g][0]) + abs(carte._POS[c][1] - carte._POS[g][1]) for g in groupes)
    sur = int(R("protections.agression.hors_de_vue_cases", 6))
    loin = sorted((c for c in sol if ecart(c) >= sur), key=lambda c: carte.distance(bot.case, c))
    for c in loin[:int(R("protections.agression.essais", 4))]:
        if await bot.marcher(c):
            _etat(bot)["menace"] = None
            bot.log("  " + T("protections.ecarte", "visé par un groupe agressif ({g}) : écarté case {c}", g=groupe, c=c))
            return True
    return False
