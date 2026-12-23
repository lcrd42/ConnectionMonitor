# ConnectionMonitor

<img src="src/ConnectionMonitor.App/Assets/app-256.png" alt="" width="96">

Programma per Windows che tiene d'occhio la connessione a Internet e aiuta a capire **dove nasce il problema** quando qualcosa non va: nel router di casa, nella rete del provider o su Internet.

## Scarica

**[Scarica l'ultima versione](https://github.com/lcrd42/ConnectionMonitor/releases/latest)**: prendi il file `ConnectionMonitor-Setup-….exe`.

1. Apri il file e conferma la richiesta di amministratore.
2. Avvia ConnectionMonitor dal menu Start.

Serve Windows 10 o 11 a 64 bit. Non c'è altro da installare.

Il setup non ha una firma digitale, quindi Windows può mostrare l'avviso "PC protetto da Windows": per proseguire scegli *Ulteriori informazioni*, poi *Esegui comunque*.

Per aggiornare il programma apri il setup più recente. Per toglierlo usa le Impostazioni di Windows, come per qualsiasi app.

## Cosa fa

- **Panoramica**: stato della connessione, latenza, jitter e pacchetti persi verso router, provider e Internet, con il grafico nel tempo e l'elenco delle interruzioni.
- **Mappa oraria**: in quali ore la connessione va peggio.
- **Traffico**: quanto scarica e carica ogni programma.
- **Test sotto carico**: controlla se la linea rallenta quando è piena, per esempio durante un download (bufferbloat).
- **Report**: riepilogo di oggi, degli ultimi 7 o degli ultimi 30 giorni.

L'app è in italiano e in inglese, con tema chiaro e scuro.

## Come funziona

L'app mostra i dati; a raccoglierli è un servizio di Windows, che lavora solo mentre l'app è aperta. Ogni 2 secondi misura la risposta di router, provider e alcuni server pubblici (Cloudflare, Google, Quad9).

## Privacy

Le misure e lo storico restano sul tuo PC, in `C:\ProgramData\ConnectionMonitor`, leggibili solo dagli amministratori. Il programma contatta solo i server che usa per le misure e non invia statistiche a nessuno.

I report contengono indirizzi della tua rete: rileggili prima di condividerli.

Disinstallando il programma lo storico resta: per eliminarlo cancella quella cartella.

## Se un gioco segnala problemi

Il traffico per programma legge gli eventi di rete di Windows e alcuni sistemi anti-cheat potrebbero non gradirlo. Se un gioco ti disconnette, prova a chiudere ConnectionMonitor mentre giochi.

## Compilare dal codice

Serve l'SDK .NET 10 o successivo.

```
dotnet build ConnectionMonitor.slnx
dotnet test --solution ConnectionMonitor.slnx
```
