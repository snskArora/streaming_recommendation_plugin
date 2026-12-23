# Rate & Recommend per Jellyfin

[![Ultima release](https://img.shields.io/github/v/release/snskArora/streaming_recommendation_plugin)](https://github.com/snskArora/streaming_recommendation_plugin/releases)
[![CI](https://github.com/snskArora/streaming_recommendation_plugin/actions/workflows/ci.yml/badge.svg)](https://github.com/snskArora/streaming_recommendation_plugin/actions/workflows/ci.yml)
[![Jellyfin 10.11.9+ | 12.0+](https://img.shields.io/badge/Jellyfin-10.11.9%2B%20%7C%2012.0%2B-00a4dc)](#requisiti-e-compatibilità)
[![Licenza: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

*[Read in English](README.md)*

Vota film e serie con 4 pollici al posto del cuore dei Preferiti.
Ricevi consigli personali da ciò che ti è piaciuto **e** da ciò che non ti è piaciuto.
Tutto gira sul tuo server.

**Indice:**
[Screenshot](#screenshot) ·
[Avvio rapido](#avvio-rapido) ·
[Come funziona](#come-funziona) ·
[Requisiti e compatibilità](#requisiti-e-compatibilità) ·
[Installazione](#installazione) ·
[Righe della home e pagina "Per te"](#righe-della-home-e-pagina-per-te) ·
[Simili in Jellyfin 12 e 10.11](#simili-in-jellyfin-12-e-1011) ·
[Configurazione](#configurazione) ·
[Voti per stagione](#voti-per-stagione) ·
[Privacy](#privacy) ·
[Backup e migrazione](#backup-e-migrazione) ·
[Disinstallazione](#disinstallazione) ·
[Risoluzione dei problemi](#risoluzione-dei-problemi) ·
[Supporto](#supporto) ·
[Contribuire e compilare](#contribuire-e-compilare) ·
[Riconoscimenti](#riconoscimenti) ·
[Licenza e avvertenze](#licenza-e-avvertenze)

## Screenshot

Gli screenshot vengono da un server di prova con una libreria inventata (Jellyfin 12, layout Modern, interfaccia in inglese).

![Voto di un film: si apre il selettore dei pollici, l'utente sceglie Amazing e il pulsante mostra il nuovo voto](assets/screenshots/rate-an-item.gif)

![Il selettore dei pollici nella pagina di un film, con i livelli Hate it, Watchable, Good e Amazing](assets/screenshots/rating-selector.png)

![Home con le righe "Recommended for you", con il motivo sotto ogni titolo, e "Watched, to rate"](assets/screenshots/home-rows.png)

![Libreria Film: i titoli votati hanno un piccolo badge col voto, quelli non votati niente](assets/screenshots/badges.png)

## Avvio rapido

1. Aggiungi i due repository in **Pannello di controllo → Plugin → Gestisci Archivi** (URL in [Installazione](#installazione)).
2. Installa **File Transformation** e **Rate & Recommend** da **Pannello di controllo → Plugin → Disponibile**.
3. Riavvia Jellyfin.
4. Ricarica il client web con **Ctrl+F5**.
5. Apri un film, scegli un pollice, poi guarda la home e la pagina **Per te**.

## Come funziona

| Livello | Valore | Significato |
|---|---|---|
| Detesto | −3 | Mostrami meno cose così |
| Guardabile | −1 | Non fa per me |
| Bello | +1 | Mi è piaciuto |
| Fantastico | +3 | Ancora cose così, per favore |

- **Si vota nella pagina del titolo.** Il selettore dei pollici sostituisce il cuore nelle pagine di film e serie.
  È l'unico punto dove dai, cambi o togli un voto.
- **Le card sono in sola lettura.** I titoli votati hanno un piccolo badge col voto. Quelli non votati niente.
- **Consigli.** Il plugin impara i tuoi gusti da generi, registi, attori, sceneggiatori, tag, studi, decenni e saghe.
  Un voto negativo conta quanto uno positivo: spinge in basso i titoli simili.
- **Spiegazioni.** Ogni consiglio dice il perché, per esempio "Perché hai amato *Alien*" o "Regista: Ridley Scott".
- **Meno di 5 voti.** Finché non hai votato 5 titoli i consigli si basano soprattutto sui voti della community.
  La pagina "Per te" dice quanti voti mancano.
- **"Già visti, da valutare".** Questa riga elenca ciò che hai visto ma non hai ancora votato, dal più recente.
  Comprende anche ciò che hai visto prima di installare il plugin.
- **Preferiti.** Fantastico aggiunge il titolo anche ai Preferiti (si può disattivare).
  Un cuore messo da un'app TV o mobile vale Fantastico (+3).
- **Quando si aggiorna.** I consigli si ricalcolano quando finisci un film o un episodio, e ogni 6 ore.

Il progetto completo, con le formule, è in [docs/DESIGN.md](docs/DESIGN.md).

## Requisiti e compatibilità

- **Jellyfin 10.11.9 o successivo**, oppure **Jellyfin 12.0 o successivo**. Jellyfin 10.11.0–10.11.8 non è supportato.
- Plugin **File Transformation**, per i pollici nel client web (vedi [Installazione](#installazione)).

| Jellyfin | Build del plugin | Provato su |
|---|---|---|
| 10.11.9 – 10.11.x | `jf10.11` | 10.11.11 |
| 12.0 e successivi | `jf12` | 12.4 |

Jellyfin sceglie da solo la build giusta dal repository.

### Cosa funziona dove

| Funzione | Client web | App TV e mobile |
|---|---|---|
| Selettore dei pollici e badge | Sì (serve File Transformation) | No: tengono il cuore, che vale +3 |
| Righe "Consigliati per te" e "Già visti, da valutare" | Sì | No |
| Pagina "Per te" | Sì | No |
| Riga "Simili, scelti per te" nelle pagine dei titoli | Sì | No |
| Jellyfin 12: "Simili" personali | Sì | Sì |
| Jellyfin 10.11: suggerimenti personali (facoltativo) | Sì | Sì |

## Installazione

| Plugin | Serve per | Repository |
|---|---|---|
| **Rate & Recommend** | Tutto | Questo progetto |
| **File Transformation** | Pollici, badge, righe e pagina "Per te" nel client web | IAmParadox27 |
| **Home Screen Sections** (facoltativo) | Righe della home gestite da Home Screen Sections | IAmParadox27 |
| **Plugin Pages** (facoltativo) | La pagina di impostazioni "Modular Home" di Home Screen Sections | IAmParadox27 |

URL dei repository:

```
https://raw.githubusercontent.com/snskArora/streaming_recommendation_plugin/main/manifest.json
https://www.iamparadox.dev/jellyfin/plugins/manifest.json
```

Il secondo repository è di un altro autore, IAmParadox27. Non fa parte di questo progetto.

I passi sono uguali su Jellyfin 10.11 e 12. Jellyfin installa la build adatta al tuo server.

1. Apri **Pannello di controllo → Plugin** e scegli **Gestisci Archivi**.
2. Scegli **+**, inserisci un nome qualsiasi e il primo URL qui sopra, poi scegli **Aggiungi**. Ripeti col secondo URL.
3. Torna in **Pannello di controllo → Plugin** e scegli **Disponibile**.
4. Apri **File Transformation**, scegli **Installa** e conferma l'avviso sui plugin di terze parti.
   Fai lo stesso con **Rate & Recommend**.
5. Riavvia Jellyfin: **Pannello di controllo → Riavvio**, poi conferma.
6. Ricarica il client web con **Ctrl+F5**.

Poi apri **Pannello di controllo → Plugin → Rate & Recommend**.
In alto la pagina dice se File Transformation e gli altri plugin sono stati trovati.
Gli aggiornamenti compaiono in **Pannello di controllo → Plugin** come per ogni altro plugin.

Senza File Transformation funzionano comunque i consigli, l'API e i "Simili" di Jellyfin 12.
La pagina delle impostazioni spiega allora come aggiungere lo script a mano.

## Righe della home e pagina "Per te"

Il plugin aggiunge due righe alla home: **Consigliati per te** e **Già visti, da valutare**.
Senza Home Screen Sections le aggiunge lo script del plugin in cima alla home. Non serve configurare niente.

### Con Home Screen Sections

Installa **Home Screen Sections** e **Plugin Pages**. Poi:

1. **Amministratore:** apri **Pannello di controllo → Plugin → Home Screen Sections**.
   Attiva **Enabled by Default** per dare la home modulare a tutti gli utenti. Salva.
2. **Ogni utente** (solo se Enabled by Default è spento, o per scegliere le sezioni): apri **Modular Home**.
   Si trova nel menu laterale (layout Legacy) o nel menu utente in alto a destra (layout Modern).
   Spunta **Enable "Modular Home"**. In **Enabled Sections** spunta **Consigliati per te** e **Già visti, da valutare**. Salva.
3. Ricarica il client web con **Ctrl+F5**.

### Dove trovare "Per te"

| Layout | Voce |
|---|---|
| Legacy (10.11, oppure 12 con Impostazioni → Schermo → Modalità di visualizzazione "Desktop (Legacy)") | Menu laterale, sotto Home |
| Modern, finestra larga (predefinito su 12) | Barra in alto e menu utente |
| Modern, finestra stretta o telefono | Menu laterale (☰), sotto Home |

Anche i titoli delle righe aprono la pagina.

## Simili in Jellyfin 12 e 10.11

### Jellyfin 12: "Simili" personali

Jellyfin 12 può ordinare gli elenchi "Simili" col gusto di ogni utente. Questi elenchi compaiono anche nelle app TV e mobile.

1. Apri **Pannello di controllo → Plugin → Rate & Recommend → Consegna**.
2. Spunta le librerie di film, serie o miste che vuoi. Salva.

Il plugin mette il suo provider per primo tra i provider dei simili di quelle librerie.
Per tornare agli elenchi di Jellyfin togli la spunta alla libreria e salva.

**Regola:** i titoli che hai votato Detesto o Guardabile non compaiono.
**Eccezione:** in una libreria con meno titoli di quelli richiesti dall'elenco compaiono in fondo.

Le righe "Perché hai guardato…" dei film di Jellyfin non cambiano.

**Casella nell'editor della libreria.** In **Pannello di controllo → Librerie** compare una casella "Rate & Recommend" tra i provider dei simili.
Non ha effetto, e può sembrare non spuntata anche quando il provider è attivo.
Jellyfin 12 tratta così ogni provider locale, compreso il suo. Usa invece le spunte nella pagina del plugin.

### Jellyfin 10.11: suggerimenti personali (facoltativo)

Jellyfin 10.11 non ha provider dei simili.
Il plugin può invece riordinare i suggerimenti di Jellyfin per tutte le app, col tuo gusto.
È spento di default.

- **Per attivarlo:** **Pannello di controllo → Plugin → Rate & Recommend → Consegna → Jellyfin 10.11: suggerimenti**.
- **Se qualcosa va storto** si spegne da solo e la pagina delle impostazioni lo dice. Riavvia Jellyfin per riattivarlo.

I dettagli tecnici sono in [docs/NOTES.md](docs/NOTES.md) (deviazione 38).
Su Jellyfin 12 usa invece i "Simili" descritti sopra.

## Configurazione

Apri **Pannello di controllo → Plugin → Rate & Recommend**.

- **Voti:** nomi e valori dei 4 livelli, comportamento dei Preferiti, segnali impliciti e modalità di voto delle serie.
- **Consegna:** righe della home, numero di titoli, voce "Per te" nei menu, provider di Jellyfin 12 e suggerimenti di 10.11.
- **Motore:** quanto conta ogni tipo di caratteristica, più le tre impostazioni qui sotto. Le modifiche valgono dal
  ricalcolo successivo.
- **Strumenti:** importa i Preferiti come Fantastico, esporta o importa i voti in CSV, ricalcola subito e mostra
  un'anteprima dei consigli di un utente.

| Impostazione | Testo di aiuto nella pagina delle impostazioni |
|---|---|
| k (smorzamento) | Evita che un solo voto decida un intero genere, attore o regista. Più alto: ogni caratteristica ha bisogno di più voti per contare. Predefinito 2. |
| Emivita in giorni | Dopo questo numero di giorni un voto conta la metà. 0: i voti vecchi contano come quelli nuovi. Predefinito 365. |
| λ diversità | 1: solo ordine del gusto. Più basso: più varietà tra i primi consigli. Predefinito 0,8. |

## Voti per stagione

Le serie TV si possono votare in 3 modi, in **Voti → Modalità di voto delle serie**:

- **Serie intera** (predefinita): un voto per serie.
- **Per stagione:** un voto per stagione. Usala quando le stagioni sono molto diverse.
- **Entrambe:** si possono votare serie e stagioni.

Ogni utente può scegliere la sua modalità nella pagina "Per te", a meno che tu non lo disattivi.
Cambiare modalità non cancella mai i voti. Quelli non usati tornano validi se torni indietro.

**Controlla prima i metadati.** Le modalità per stagione hanno bisogno dei crediti di ogni episodio: registi,
sceneggiatori e guest star. Senza, funzionano quasi come "Serie intera".
Aggiorna i metadati delle serie da TMDb o TVDb prima di cambiare.
La pagina delle impostazioni mostra quante stagioni non hanno crediti per episodio.

**Serie antologiche:** aggiungi alla serie il tag `anthology` (o `antologia`).
I consigli suggeriscono allora la stagione più adatta invece della stagione 1.

## Privacy

- Il plugin **non fa chiamate di rete** e **non invia dati d'uso**.
  Quando controlli gli aggiornamenti, è Jellyfin a scaricare gli URL dei repository.
- I voti restano sul tuo server, un file per utente:
  `<dati di Jellyfin>/plugins/configurations/Jellyfin.Plugin.RatingsRecs/ratings/<userId>.json`
  (in Docker di solito `/config/plugins/configurations/…`).
  Sono anche copiati sui campi voto, "mi piace" e Preferiti di Jellyfin.
- Ogni utente vede solo i propri voti e consigli.
  Gli amministratori possono leggere, esportare, cambiare e cancellare i voti degli altri utenti.
- Cancellare un utente in Jellyfin cancella anche i suoi file di voti.
- **Ferma Jellyfin prima di modificare o ripristinare questi file a mano.** Un server acceso li sovrascrive.

## Backup e migrazione

**Backup:** usa uno di questi metodi.

- Copia la cartella `ratings/` indicata sopra (tutti gli utenti).
- Oppure apri **Strumenti**, scegli un utente e premi **Esporta CSV**. Ripeti per ogni utente.

**Ripristino o passaggio a un nuovo server, anche da 10.11 a 12:**

1. Installa il plugin sul nuovo server (la build giusta viene scelta da sola).
2. Apri **Strumenti**, scegli l'utente e premi **Importa CSV**. Ripeti per ogni utente.

L'importazione scrive anche i campi voto, "mi piace" e Preferiti di Jellyfin, con le stesse regole del voto dato nella pagina del titolo.
Jellyfin consiglia di togliere i plugin di terze parti prima di un aggiornamento importante: esporta prima.

## Disinstallazione

1. Apri **Pannello di controllo → Plugin → Rate & Recommend** e scegli **Disinstalla**.
2. Riavvia Jellyfin.
3. Ricarica il client web con **Ctrl+F5**.

Su Jellyfin 12 il nome del provider resta nelle impostazioni delle librerie. Jellyfin lo ignora quando il plugin non c'è più.

**Cosa resta, per scelta:** le copie dei voti sui campi voto, "mi piace" e Preferiti di Jellyfin, e i file dei voti.

**Per togliere tutto:** dopo il passo 2 cancella la cartella
`plugins/configurations/Jellyfin.Plugin.RatingsRecs/` e il file `Jellyfin.Plugin.RatingsRecs.xml` accanto.

## Risoluzione dei problemi

**I pollici non compaiono.**
Controlla che File Transformation sia installato e attivo, poi ricarica con **Ctrl+F5**.
La pagina delle impostazioni mostra lo stato di ogni integrazione.

**"Modular Home" o un'altra voce di Plugin Pages mostra "Page not found".**
Il browser ha tenuto una copia vecchia dei file web di Jellyfin. Svuota la cache quando Jellyfin è avviato del tutto:

- **Chrome / Edge:** premi **F12**, clic destro sul pulsante di ricarica, scegli **Svuota la cache e ricarica manualmente**.
- **Firefox:** premi **Ctrl+Maiusc+Canc**, spunta solo **Cache**, scegli **Cancella adesso**, poi ricarica.

Evita di aprire il client web nei primi secondi dopo l'avvio di Jellyfin. La causa è descritta in
[docs/NOTES.md](docs/NOTES.md#pagina-non-trovata-dopo-un-riavvio).

**La pagina delle impostazioni sembra vecchia o mostra chiavi non tradotte.** Ricarica il pannello con **Ctrl+F5**.

**La pagina delle impostazioni dice che la build è per l'altra versione di Jellyfin.**
È stato installato uno zip a mano. Disinstallalo e installa il plugin da **Pannello di controllo → Plugin → Disponibile**.

**I consigli sembrano generici.** Vota almeno 5 titoli. Controlla che i metadati della libreria abbiano generi e persone.

### Cosa allegare a una segnalazione

- **Log del server:** **Pannello di controllo → Log**. Le righe del plugin iniziano con `Rate & Recommend:`.
- **Console del browser:** premi **F12**, apri **Console**. Le righe del plugin iniziano con `[RatingsRecs]`.
- **Versioni:** Jellyfin, il plugin, File Transformation e Home Screen Sections, se installato.
- **Layout web:** Legacy o Modern, e il browser.
- **Pagina delle impostazioni:** uno screenshot del riquadro di stato in alto.

## Supporto

- **Bug:** [apri una issue](https://github.com/snskArora/streaming_recommendation_plugin/issues/new/choose).
- **Domande e idee:** [Discussions](https://github.com/snskArora/streaming_recommendation_plugin/discussions).
- **Problemi di sicurezza:** segnalali in privato, come spiegato in [SECURITY.md](SECURITY.md).

## Contribuire e compilare

I contributi sono benvenuti. Leggi prima [CONTRIBUTING.md](CONTRIBUTING.md).
Spiega la compilazione, i test, i server Docker di prova e il processo di rilascio.

```bash
dotnet test Jellyfin.Plugin.RatingsRecommendations.sln -c Release
./build.ps1   # Windows; ./build.sh su Linux/macOS
```

Gli zip finiscono in `artifacts/`. Per compilare servono gli SDK .NET 9 e 10.

## Riconoscimenti

- [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation),
  [Home Screen Sections](https://github.com/IAmParadox27/jellyfin-plugin-home-sections) e
  [Plugin Pages](https://github.com/IAmParadox27/jellyfin-plugin-pages) di IAmParadox27.
- Il [modello ufficiale di plugin per Jellyfin](https://github.com/jellyfin/jellyfin-plugin-template).

## Licenza e avvertenze

[GPL-3.0](LICENSE). Questo software è fornito senza alcuna garanzia.

This project is not affiliated with or endorsed by the Jellyfin project.
(Questo progetto non è affiliato al progetto Jellyfin né approvato da esso.)
