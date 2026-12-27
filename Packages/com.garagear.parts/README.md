# Garage AR - Parti auto

Prototipo: inquadri l'auto, il pezzo sotto il mirino si accende con un velo a mesh e ne appare il nome.
Un tocco sul pezzo evidenziato ferma il riconoscimento, ne estrae la mesh una volta sola e poi riparte.
In basso: **Scan** riconosce, **Mesh** mostra le mesh ottenute, nello spazio e come schede.

## Avvio
1. Progetto Unity 6.7 LTS, template Universal 3D.
2. Copia la cartella `com.garagear.parts` dentro `Packages/` del progetto.
3. Menu **Garage AR > Prepara scena e impostazioni**, poi Play (usa la webcam, senza AR).
   Senza webcam: assegna una foto a `Test Image` sul componente Part Highlighter.
4. iOS: Switch Platform, imposta il tuo Team in Player Settings, Build And Run.
   Su iPhone la fotocamera e' quella di ARKit (AR Foundation). Il menu al punto 3 attiva anche il loader ARKit
   e lo sfondo AR in URP; su una scena gia' pronta basta **Garage AR > Configura AR per iOS**.

## Come funziona
- `PartHighlighter`: fotocamera, Sentis (`com.unity.ai.inference`), semaforo `_extracting`, modalita' Scan / Mesh.
- `PartAnalyzer`: pulizia delle maschere, pezzo puntato, campo da cui si estrae il contorno. Non dipende da UnityEngine.
- `ArRig`: sessione ARKit creata da codice, punti tracciati, ancore. Origine a zero: spazio di sessione = mondo, in metri.
- `PartExtractor`: maschera -> contorno -> profondita' -> mesh. Usa la posa del fotogramma della maschera, non quella del tocco.
- `ShapeBuilder`, `DepthFit`: contorno, triangolazione, stima del piano. Non dipendono da UnityEngine.
- `PartMesh`: un componente = un GameObject con mesh e materiale propri. `Color` cambia solo quel pezzo.
- `PartHud`, `RoundedBox`: interfaccia e riquadri arrotondati (shader SDF nostro).
- `Shaders/PartEffect.hlsl`: l'effetto. Densita' della mesh e contorni si regolano dal componente.
- `Sync Overlay To Frame`: mostra il fotogramma su cui e' stata calcolata la maschera. Il velo non scivola,
  ma la fluidita' del video segue quella del riconoscimento. Vale solo senza AR: con ARKit il video e' sempre
  dal vivo ed e' la maschera a essere ruotata insieme al telefono.

## Profondita' e limiti
L'iPhone senza LiDAR non misura la superficie. La distanza si ricava, in ordine di preferenza:
1. `Plane`: piano adattato ai punti ARKit che cadono dentro il contorno (RANSAC, almeno 8 punti ben distribuiti).
2. `Distance`: pochi punti, distanza mediana e pezzo supposto frontale.
3. `TypicalSize`: nessun punto, distanza dalla misura tipica di quel pezzo. Le misure hanno `~` nella scheda.

La mesh e' **piana**: contorno e posizione sono del pezzo, la curvatura no. Vernice lucida e vetri danno pochi punti:
conviene muoversi di lato un paio di secondi prima di toccare. Le mesh durano quanto la sessione dell'app.
La forma vera arrivera' dalla scansione da piu' angolazioni.

## Licenze
- Modello addestrato su *Carparts-seg* (CC BY 4.0). Dataset originale: Gianmarco Russo, car-seg v4 (2023),
  https://universe.roboflow.com/gianmarco-russo-vt9xr/car-seg-un1pm/dataset/4. Maschere riviste da Ultralytics.
  Classi unite e immagini aumentate per questo progetto. La citazione va riportata nei crediti dell'app.
- Rete di partenza: EfficientNet-Lite0 da `timm` (Apache 2.0).
- Nessun codice Ultralytics (AGPL) e' incluso.
