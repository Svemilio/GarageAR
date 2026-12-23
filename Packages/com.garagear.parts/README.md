# Garage AR - Parti auto

Prototipo: inquadri l'auto, il pezzo sotto il mirino si accende con un velo a mesh e ne appare il nome.
Un tocco blocca il pezzo, un altro lo libera.

## Avvio
1. Progetto Unity 6.7 LTS, template Universal 3D.
2. Copia la cartella `com.garagear.parts` dentro `Packages/` del progetto.
3. Menu **Garage AR > Prepara scena e impostazioni**, poi Play (usa la webcam).
   Senza webcam: assegna una foto a `Test Image` sul componente Part Highlighter.
4. iOS: Switch Platform, imposta il tuo Team in Player Settings, Build And Run.

## Come funziona
- `PartHighlighter`: fotocamera, Sentis (`com.unity.ai.inference`), interfaccia.
- `PartAnalyzer`: pulizia delle maschere, pezzo puntato, asse a cui agganciare la mesh. Non dipende da UnityEngine.
- `Shaders/PartEffect.hlsl`: l'effetto. Densita' della mesh e contorni si regolano dal componente.
- `Sync Overlay To Frame`: mostra il fotogramma su cui e' stata calcolata la maschera. Il velo non scivola,
  ma la fluidita' del video segue quella del riconoscimento. Da spegnere sui telefoni lenti.

La sagoma e' 2D: la mesh 3D vera arrivera' dalla scansione dell'auto.

## Licenze
- Modello addestrato su *Carparts-seg* (CC BY 4.0). Dataset originale: Gianmarco Russo, car-seg v4 (2023),
  https://universe.roboflow.com/gianmarco-russo-vt9xr/car-seg-un1pm/dataset/4. Maschere riviste da Ultralytics.
  Classi unite e immagini aumentate per questo progetto. La citazione va riportata nei crediti dell'app.
- Rete di partenza: EfficientNet-Lite0 da `timm` (Apache 2.0).
- Nessun codice Ultralytics (AGPL) e' incluso.
