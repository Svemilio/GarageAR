// Velo a mesh sulle parti dell'auto. Lavora in spazio gamma.
// Restituisce il colore da sommare (rgb) e quanto resta dell'immagine sotto (a).
// uv: origine in basso a sinistra. Il centro e l'asse del pezzo arrivano nello stesso spazio.

uniform sampler2D _P0;      // classi 1-4
uniform sampler2D _P1;      // classi 5-8
uniform sampler2D _P2;      // classi 9-12
uniform sampler2D _Focus;   // maschera del pezzo puntato
uniform float4 _FocusFrame; // centro (xy), asse (zw)
uniform float4 _FocusInfo;  // classe, eta' in secondi, semilunghezza, intensita'
uniform float4 _View;       // aspect, tempo, intensita' dei pezzi non puntati, celle della mesh

void GarageRank(float p, float id, inout float3 r) // r = (migliore, secondo, classe)
{
    if (p > r.x) { r = float3(p, r.x, id); }
    else if (p > r.y) { r.y = p; }
}

void GarageRank4(float4 p, float id, inout float3 r)
{
    GarageRank(p.x, id, r);
    GarageRank(p.y, id + 1.0, r);
    GarageRank(p.z, id + 2.0, r);
    GarageRank(p.w, id + 3.0, r);
}

float GarageHash(float2 p)
{
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
}

void GarageMix(inout float4 o, float3 c, float k)
{
    o = float4(lerp(o.rgb, c, k), o.a * (1.0 - k));
}

float4 GaragePartEffect(float2 uv)
{
    float4 a = tex2D(_P0, uv);
    float4 b = tex2D(_P1, uv);
    float4 c = tex2D(_P2, uv);
    float4 one = float4(1.0, 1.0, 1.0, 1.0);
    float bg = saturate(1.0 - dot(a, one) - dot(b, one) - dot(c, one));
    float3 r = float3(bg, 0.0, 0.0);
    GarageRank4(a, 1.0, r);
    GarageRank4(b, 5.0, r);
    GarageRank4(c, 9.0, r);

    float margin = r.x - r.y;
    float isPart = step(0.5, r.z);
    float inside = isPart * smoothstep(0.0, 0.12, margin);
    // Distanza dal bordo in pixel: contorno sottile anche dove la rete e' poco sicura.
    float px0 = margin / max(fwidth(margin), 0.004);
    float rim = isPart * (1.0 - smoothstep(1.5, 4.0, px0)) * (1.0 - smoothstep(0.25, 0.6, margin));

    float focusOn = _FocusInfo.w;
    float focus = focusOn * step(abs(r.z - _FocusInfo.x), 0.5) * smoothstep(0.3, 0.7, tex2D(_Focus, uv).r);

    // Pezzi riconosciuti ma non puntati: solo un contorno chiaro.
    float3 ice = float3(0.80, 0.95, 1.0);
    float idle = (1.0 - focus) * _View.z;
    float4 col = float4(0.0, 0.0, 0.0, 1.0 - 0.28 * focusOn * (1.0 - focus));
    GarageMix(col, ice, idle * (0.07 * inside + 0.55 * rim));

    // Pezzo puntato: mesh triangolare ancorata al suo asse.
    float2 d = (uv - _FocusFrame.xy) * float2(_View.x, 1.0);
    float2 ax = _FocusFrame.zw;
    float ext = max(_FocusInfo.z, 0.02);
    float2 q = float2(dot(d, ax), dot(d, float2(-ax.y, ax.x))) / ext;
    float reveal = _FocusInfo.y * 2.6 - 1.35;             // fronte che attraversa il pezzo
    float shown = smoothstep(-0.12, 0.12, reveal - q.x);
    float front = exp(-abs(reveal - q.x) * 9.0);

    float2 g = q * (1.0 + 0.10 * dot(q, q)) * _View.w;    // leggera curvatura
    float2 s = float2(g.x - g.y * 0.57735, g.y * 1.15470);
    float2 cell = floor(s);
    float2 f = frac(s);
    float up = step(1.0, f.x + f.y);
    float3 bary = up > 0.5 ? float3(1.0 - f.x, 1.0 - f.y, f.x + f.y - 1.0) : float3(f.x, f.y, 1.0 - f.x - f.y);
    float px = max(max(fwidth(s.x), fwidth(s.y)), 0.0001);
    px = min(px, 0.2);
    float edge = min(bary.x, min(bary.y, bary.z));
    float wire = 1.0 - smoothstep(px * 0.35, px * 1.4, edge);
    float node = smoothstep(1.0 - px * 4.0, 1.0 - px * 2.4, max(bary.x, max(bary.y, bary.z)));
    float facet = GarageHash(cell + up * 17.0);
    float pulse = 0.5 + 0.5 * sin(_View.y * 1.7 + facet * 6.2831);

    float3 cyan = float3(0.10, 0.82, 1.0);
    float3 hot = float3(0.80, 1.0, 1.0);
    float k = focus * shown;
    GarageMix(col, cyan, k * inside * (0.20 + 0.16 * facet + 0.07 * pulse));
    col.rgb += cyan * k * inside * wire * 0.62;
    col.rgb += hot * k * inside * node * 0.55;
    GarageMix(col, hot, focus * rim * (0.35 + 0.60 * shown));
    col.rgb += hot * focus * inside * front * 0.75;
    return saturate(col);
}
