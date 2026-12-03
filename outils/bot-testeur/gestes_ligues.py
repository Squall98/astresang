"""Combat sans monstre au départ (D1b-298b) : Kolizéum, duel. Geste :
    jouer-ici [attente_s=15] [<options du joueur de combat>]   attend que le combat commence (placement), s'y place, se
                                                               déclare prêt et le joue jusqu'au bout (comme « jouer-combat »
                                                               du second, mais pour le premier bot)
"""
import asyncio
import time

C = None


async def g_jouer_ici(bot, d, ctx):
    attente = float(d.get("attente_s", 15))
    fin = time.monotonic() + attente
    while not bot.combat.actif and time.monotonic() < fin:
        await asyncio.sleep(0.2)
    if not bot.combat.actif:
        raise C.EchecGeste(C.BOT, "jouer-ici : le combat n'a pas commencé après %s s" % attente)
    C.options_combat(bot, {k: v for k, v in d.items() if k != "attente_s"})
    await C.finir_le_combat(bot, ctx, placer=True)


def gestes(campagne):
    global C
    C = campagne
    return {"jouer-ici": (g_jouer_ici, "attente_s")}
