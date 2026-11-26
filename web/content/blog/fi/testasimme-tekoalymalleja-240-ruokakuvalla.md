---
# ── PLACEMENT ─────────────────────────────────────────────────────────────
# Adaptation (FI) of en/ai-food-photo-test.md. Same `id` links the language versions.
# Placement and in-app links: as in the EN master. Numbers identical to the EN master (S0 benchmark
# 12 Nov 2026 + real-photo run 13 Nov 2026); no costs. Model names published (confirm in REVIEW.md).
# URL:          /fi/blog/testasimme-tekoalymalleja-240-ruokakuvalla
# Hub link:     /fi/recipes/cuisine/greek
# ──────────────────────────────────────────────────────────────────────────
draft: false
id: ai-food-photo-test
title: "Testasimme 6 tekoälymallia 240 ruokakuvalla. Tässä, missä ne onnistuvat ja missä eivät"
seoTitle: "Testasimme 6 tekoälymallia 240 ruokakuvalla | FridgeFork"
description: "Kuinka hyvin tekoäly tunnistaa ruoan kuvasta? Testasimme kuutta mallia 240 kuvalla ennen SnapMyFridgeä. Mikä toimi, mikä ei ja mitä se muutti sovelluksessa."
date: 2026-12-15
updated: 2026-12-15
author: fridgefork-team
image: /images/blog/ai-food-photo-test.webp
ogImage: /images/blog/ai-food-photo-test-og.jpg
imageAlt: "Viipaloitua kurkkua, retiisejä, kyssäkaalia, juustoa, avokadoa ja parsakaalia tarjottimella tummalla puupöydällä ylhäältä kuvattuna"
tags: [snapmyfridge]
features: [snapmyfridge]
pillar: false
takeaways:
  - "Pöydälle levitetyssä ruoassa paras malli osui oikeaan 96 %:ssa tapauksista, kun se oli varma."
  - "Kauppojen ja torien hyllyt olivat kaikille malleille vaikeita, joten SnapMyFridgeä ei ole tehty niille."
  - "Avoimen jääkaapin kuvia on testeissämme vielä liian vähän varmaan johtopäätökseen."
  - "Siksi sovellus pyytää tarkistamaan jokaisen tuotteen eikä koskaan arvaa määriä tai päiväyksiä."
faq:
  - q: "Kuinka tarkasti tekoäly tunnistaa ruoan kuvista?"
    a: "Testissämme paras malli osui oikeaan 96 %:ssa niistä tuotteista, joista se oli varma, kun ruoka oli levitetty pöydälle, ja löysi 94 % tuotteista. Täysissä näkymissä, kuten kaupan hyllyillä, tarkkuus laski."
  - q: "Mitä tekoälymallia SnapMyFridge käyttää?"
    a: "Gemini 3.5 Flash-Litea, joka pärjäsi testissämme parhaiten. Jos se ei ole käytettävissä, SnapMyFridge vaihtaa Gemma 4 31B -malliin."
  - q: "Lisääkö SnapMyFridge ruoat automaattisesti?"
    a: "Ei. Se ehdottaa listaa, rastittaa vain tuotteet, joista se on varma, eikä mitään lisätä jääkaappiisi ennen kuin vahvistat."
recipes:
  - new-and-improved-greek-salad
  - shakshuka-with-red-peppers-and-cumin
cta:
  feature: snapmyfridge
  label: "Katso, miten SnapMyFridge toimii"
  href: /fi/snap-my-fridge
---

Ennen kuin rakensimme SnapMyFridgen, halusimme tietää yhden yksinkertaisen asian: pystyykö tekoälymalli katsomaan kuvaa ruoastasi ja kertomaan, mitä siinä on, niin luotettavasti, että siitä on hyötyä? Testasimme siksi kuutta mallia 240 ruokakuvalla ja ajoimme sitten kaksi parasta vielä oikeilla puhelinkuvilla. Tässä tulokset, myös ne kohdat, jotka eivät menneet hyvin.

## Näin testasimme

- **240 kuvaa** ruoasta erilaisissa tilanteissa: kotipöydälle levitettyjä ostoksia, pakattuja tuotteita, jääkaappien sisäkuvia sekä kauppojen ja torien hyllyjä. Mukana oli myös kuvia, joissa ei ollut ruokaa lainkaan.
- **382 tuotetta** merkittynä oikeiksi vastauksiksi.
- **Kuusi mallia**, joista jokaista pyydettiin luettelemaan näkemänsä ruoat ja kertomaan, kuinka varma se on, samassa tiukassa vastausmuodossa, jota sovellus käyttää.

Rehellinen varaus: myös oikeat vastaukset merkitsi tekoälymalli, eikä ihminen tarkistanut niitä yksitellen. Pidä lukuja vahvana suuntana, älä laboratoriotuloksena.

Mittasimme kahta asiaa. **Tarkkuus**: kun malli nimeää tuotteen, kuinka usein se on oikeassa? **Kattavuus**: kuvassa oikeasti olevista tuotteista kuinka monta se löysi? F1-luku yhdistää nämä yhdeksi luvuksi nollan ja yhden välillä.

## Tulokset

Tilanteessa, jota varten SnapMyFridge on tehty, eli kotipöydälle levitetty ruoka:

| Malli | Oikeassa, kun varma | Löydetyt tuotteet | Kokonaistulos (F1) | Hitaimmat 5 % vastauksista |
|---|---|---|---|---|
| Gemini 3.5 Flash-Lite | 96 % | 94 % | 0,82 | 7,1 s |
| Gemma 4 31B | 91 % | 94 % | 0,79 | 11,2 s |
| Gemma 4 26B | 90 % | 91 % | 0,73 | 8,2 s |
| GPT-6 Luna Pro | 93 % | 92 % | 0,73 | 8,8 s |

Kokonaistulos koskee kaikkia 240 kuvaa, joten se on pöytäsarakkeita matalampi: kauppa- ja torikuvat laskevat sitä (niistä lisää alempana).

Kaksi muuta mallia, Qwen-perheestä, eivät päässeet taulukkoon. Päättelytila pois päältä ne vastasivat lähes jokaiseen kuvaan ”ei ruokaa”, ja päättelytila päällä niiltä loppui tila ennen kuin ne ehtivät vastata.

**Pakatuista tuotteista** kaksi parasta mallia löysi 97 % ja osui oikeaan noin 89–91 %:ssa tapauksista.

## Toinen testi oikeilla puhelinkuvilla

Päivää myöhemmin ajoimme kaksi parasta mallia 44 oikealla puhelinkuvalla, sellaisilla, joita ihmiset oikeasti ottavat. Suurin osa osui SnapMyFridgen käyttötarkoituksen ulkopuolelle: ravintola-annoksia ja noutopöytiä, kauppojen kylmäaltaita ja hyllyjä sekä kymmenkunta kuvaa ilman ruokaa. Vain muutamassa näkyi kodin jääkaappi, kylmiö tai pöydälle levitetty ruoka.

- Gemini 3.5 Flash-Lite säilytti johtonsa: kokonaistulos 0,79, kun Gemma 4 31B sai 0,66, ja jokainen vastaus oli oikeassa muodossa.
- Niissä harvoissa jääkaappi- ja kylmiökuvissa Gemini löysi kaikki 15 merkittyä tuotetta. Neljä kuvaa on aivan liian vähän tulokseksi, joten emme sellaista väitä.
- Kuvissa, joissa ei ollut ruokaa, se keksi tuotteen keskimäärin joka kuudenteen kuvaan.

## Mikä meni pieleen

**Kaupat ja torit.** Hyllyjen ja torikojujen kuvissa jokainen malli osui oikeaan vain noin 46 %:ssa tapauksista. Osin syy on merkintätavassamme (jokaisesta hyllystä listattiin vain osa), mutta näkymä on myös yksinkertaisesti vaikea. SnapMyFridgeä ei ole tehty kauppakuville.

**Avoimet jääkaapit.** Kummassakin testissä aitoja kuvia avoimista kodin jääkaapeista on vielä vain muutama. Se ei riitä luotettavaan johtopäätökseen, joten keräämme niitä lisää. Siihen asti suosittelemme ottamaan ruoat jääkaapista ja levittämään ne pöydälle.

**Kuvat ilman ruokaa.** Ensimmäisessä testissä suurin osa ”keksityistä” tuotteista tuli leikkikeittiön kuvista, jotka olimme merkinneet ruoattomiksi. Ilman niitä mallit eivät juuri koskaan keksineet mitään.

**Bugi, joka piilotti oikeat vastaukset.** Yksi malli listasi joskus oikeat ruoat ja sanoi samassa vastauksessa, ettei kuvassa ole ruokaa. Tarkistuksemme uskoivat jälkimmäistä ja hylkäsivät listan. Korjasimme sen: tuotelista, joka ei ole tyhjä, voittaa nyt aina.

**Tuotemerkit.** Merkin erottaminen tuotenimestä (”Valio” vai ”maito”) osoittautui epäluotettavaksi, joten emme yritä. SnapMyFridge vertaa näkemäänsä valikoimamme tuotteisiin ja näyttää valikoiman nimen.

## Mitä se muutti sovelluksessa

Testi muovasi SnapMyFridgeä enemmän kuin mikään suunnittelupalaveri:

- **Paras malli johtaa.** Valitsimme päämalliksi Gemini 3.5 Flash-Liten ja varalle Gemma 4 31B:n, jos ensimmäinen ei ole käytettävissä.
- **Varmuus ratkaisee rastit.** Vain tuotteet, joista malli on varma *ja* jotka vastaavat selvästi valikoiman tuotetta, päätyvät ryhmään ”Valmiina lisättäväksi” rastitettuina. Kaikki muu on ryhmässä ”Tarkista nämä” ilman rastia, syy näkyvissä.
- **Sinä vahvistat kaiken.** Mitään ei lisätä jääkaappiisi ennen kuin painat painiketta.
- **Ei arvattuja määriä tai päiväyksiä.** Tekoäly ei koskaan anna painoja, pakkauskokoja tai päiväyksiä. Korkeintaan se ehdottaa lukumäärää, kuten ”3 kpl?”, ja vain sinä voit hyväksyä sen.
- **Selkeät kuvausvinkit.** Levitä ruoat esille, pidä etiketit näkyvissä ja kuvaa hyvässä valossa. Koko lista: [hyvä jääkaappikuva tekoälylle](/fi/blog/hyva-jaakaappikuva-tekoalylle).

[Katso, miten SnapMyFridge toimii](/fi/snap-my-fridge)

Tämän artikkelin kuva on juuri sellainen asettelu, joka pärjäsi parhaiten: kaikki levällään, mikään ei päällekkäin. Siitä on jo puoli kreikkalaista salaattia tai shakshukaa (reseptit alla), tai jotain [kreikkalaisista resepteistämme](/fi/recipes/cuisine/greek).

Mietitkö, mitä kuvallesi tapahtuu? Lue [jääkaappikuvasi ja tietosuoja](/fi/blog/jaakaappikuvan-tietosuoja).
