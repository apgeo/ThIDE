# English → Romanian term list

The terms the Romanian documentation (`docs/ro/`) uses for recurring English ones. It is for
translators and is not published on the documentation site.

**Precedence.** A label the reader sees on screen — a menu, a button, a panel title, a setting —
is quoted exactly as the Romanian UI shows it (`ThIDE/Resources/Strings.ro.resx`, without the `_`
access-key marker), even where it differs from this list. This list governs running prose.

**Style.** Address the reader formally in the plural (*dumneavoastră*; *deschideți*, *apăsați*).
Write ș and ț with a comma below (U+0219, U+021B), never with a cedilla. Quote with „…”. Keep code,
Therion keywords (`survey`, `centreline`, `equate`, `scrap`, `map`, `fix`, `input`…), file names,
diagnostic codes, key names (Ctrl, Shift, Enter, Esc) and settings keys in English.

| English | Romanian | Notes |
|---|---|---|
| cave | peșteră | |
| caver | speolog | |
| cave survey (the activity) | topografie speologică | |
| survey (a surveyed unit, Therion `survey`) | topografie | UI: *Topografie*; the keyword stays `survey` |
| survey file | fișier de topografie | UI: *Leagă un fișier de topografie…* |
| surveyor | topograf | |
| trip (survey trip) | ieșire | UI: *Ieșire nouă…* |
| station | stație | UI: *Stații* |
| leg | viză (pl. vize) | UI: *Vize*; never *tronson*, *segment* or *Vizări*. A leg and a shot are both *viză*; where a sentence names both, the single reading is a *măsurătoare* (UI: *Măsurători pe viză*) |
| shot | viză (pl. vize) | UI: *Lipește ca date de vize…*, tab *Vize* |
| shot (one reading of a leg, when the leg is named too) | măsurătoare | UI: *Măsurători pe viză* |
| splay | radiere (pl. radieri) | UI: *Radieri*; never *radială*, *viză radială* or *vizură* |
| centreline | drumuire (pl. drumuiri) | the keyword stays `centreline`; never *poligonală* or *poligonație* |
| loop / loop closure | buclă / închiderea buclei | |
| misclosure | eroare de închidere | |
| length | lungime | |
| depth | adâncime | |
| height (HUD, elevation range) | înălțime | UI: *Înălțime* |
| azimuth / compass bearing | azimut | |
| clino / inclination | înclinare | |
| magnetic declination | declinație magnetică | |
| extended elevation | profil desfășurat | UI: *extend (profil desfășurat)* |
| plan (projection) | plan | |
| entrance | intrare | UI: *Intrări* |
| fixed point / fixed station | punct fix / stație fixă | UI: *puncte fixe* |
| lead (exploration lead) | pistă (de explorare) | UI: *Piste*; the Leads register is *registrul de piste* |
| passage end (open, unexplored) | continuare | UI: *Arată toate continuările* |
| passage end | capăt de galerie | |
| passage | galerie | |
| wall(s) | pereți | UI: *Pereți* |
| surface (terrain) | suprafață | UI: *Suprafață* |
| scrap | schiță | UI: *Schiță*; the keyword stays `scrap` |
| sketch (drawing) | schiță | |
| map (Therion map) | hartă | |
| equate (the link) | echivalare | UI: *Echivalare*; the keyword stays `equate` |
| project | proiect | |
| workspace | spațiu de lucru | UI: *Spațiu de lucru* |
| folder | dosar | UI: *Deschide dosar…* |
| file | fișier | |
| thconfig | thconfig | not translated |
| active thconfig | thconfig-ul activ | |
| compile / compilation | a compila / compilare | UI: *Compilează* |
| build (a target, an export) | a compila / compilare | UI: *Compilează ținta* |
| export (noun / verb) | export / a exporta | |
| import | import / a importa | |
| output (files of a build) | rezultat / fișiere de ieșire | UI panel: *Ieșire* |
| diagnostic | diagnostic (pl. diagnostice) | UI: *Diagnostice* |
| error / warning / hint | eroare / avertisment / indiciu | |
| quick fix | remediere rapidă | UI: *Remediere rapidă* |
| fix all | corectează toate | UI: *Corectează toate „…” din spațiul de lucru…* |
| preview | previzualizare | |
| undo / redo | anulare / refacere | |
| settings | setări | UI: *Setări* |
| keyboard shortcut | scurtătură de tastatură | UI: *Scurtături tastatură* |
| command palette | paletă de comenzi | UI: *Paletă de comenzi* |
| panel / tab / toolbar | panou / filă / bară de instrumente | |
| layout (of the panels) | aranjament | UI: *Vizualizare → Aranjament*; *aspect* is a scene's look in the Blender chapter |
| external tools | unelte externe | UI: *Setări → Unelte externe* |
| status bar | bară de stare | |
| notification (toast) | notificare | |
| outline (the document outline panel) | structura documentului | UI: *Structura documentului*; *contur* is kept only for a drawn outline and the cut-away *Footprint* option |
| object browser | navigator de obiecte | UI: *Navigator obiecte* |
| Mainline Preview | previzualizare drumuire | UI: *Previzualizare drumuire*; with the article, *Previzualizarea drumuirii* |
| 3D viewer / map viewer | vizualizator 3D / vizualizator de hărți | |
| snippet (code template) | fragment de cod | UI: *Fragment* |
| thconfig fragment | fragment de thconfig | UI: *Salvează ca fragment…* |
| template | șablon | UI: *Nou din șablon…* |
| macro / task / hook | macro (pl. macrouri) / sarcină / hook | UI: *Macrouri*, *Sarcini*; *hook* stays |
| workspace trust | încredere în spațiul de lucru | |
| incoming folder | dosarul de intrare | UI: *Urmărește dosarul de intrare* |
| assistant (AI) | asistent | |
| strike / dip | direcție / înclinare (strat) | structural geology |
| fault / bedding plane / joint | falie / plan de stratificație / diaclază | |

## Also settled during the first translation

| English | Romanian | Notes |
|---|---|---|
| plugin | plugin (pl. pluginuri) | as the UI writes it |
| render / rendering | randare / a randa | Blender |
| preset | presetare | |
| wrapper survey / wrapper `.th` | topografie de legătură / fișier `.th` de legătură | Scaffold Project |
| loop adjustment / adjusted | compensarea buclelor / compensat | |
| vertical range | denivelare | UI: `Dash_VerticalRange` |
| stale (output) | învechit | UI: `Gen_State_Stale` |
| hover card | card informativ | |
| tooltip | indicație (tooltip) | |
| toast | notificare flotantă | |
| sidecar (file) | fișier însoțitor | |
| stereonet | stereogramă | UI |
| dead end | capăt închis | |
| blunder / outlier | greșeală grosolană / valoare aberantă | |
| foresight / backsight | viză directă / viză inversă | |
| headless | fără interfață grafică (headless) | |
| gesture (keyboard) | combinație (de taste) | UI: *Combinație* |
| breadcrumb | cale de navigare | |
| trust a folder | a acorda încredere dosarului | |
| shot (of a film; Blender animation) | secvență | UI: *Adaugă secvență*; a survey shot stays *viză* |
| storyboard | storyboard | UI: tab *Storyboard* (the English word is kept) |
| tour (of a cave's branches; Blender animation) | parcurs | UI: *parcurs*; *tur* is not used for it |
| composite preset | presetare compusă | UI: *Presetare compusă* |
| side passage | galerie laterală | UI: *Galeriile laterale ale parcursului* |
| end card | cadru de final | UI: *Cadru de final* |
| draft (a quick Blender render to check the camera) | variantă de probă | UI: *Variantă de probă a secvenței*, *Variante de probă pentru toate*; not *schiță*, which is a scrap or a sketch |
| draft (any other first version) | ciornă | not used for a render |
| branch (of a cave, in a tour) | ramură | |
| bypass (a branch that rejoins the main passage) | ocolire | a tour's own text: *Ocolire 2 · 40 m* |
| make (a scene, Blender) | a realiza | UI: *Playerul nu poate realiza această scenă* |
| survey (the act of surveying) | topografiere | UI: *În ordinea topografierii* |
| fade | estompare | |
| fade in / fade out | estompare din negru / estompare în negru | UI: *Estompare din negru (secunde)* |
| dip (to black, to a colour) | estompare prin negru / printr-o culoare | UI: *Estompare prin negru* |
| cut (between shots) | tăietură | UI: *Tăietură* |
| dissolve | suprapunere | UI: *Suprapunere* |
| pass (a camera pass; a processing pass) | trecere | the only meaning *trecere* keeps in the Blender chapter |
| title card | cadru de titlu | |
| caption | subtitrare | UI: *Subtitrări* |
| credits (line) | (linie de) credite | UI: *Linie de credite* |
| scale bar / north arrow / depth legend | scară grafică / săgeata nordului / legenda adâncimii | UI |
| reveal (the cave appearing part by part) | dezvăluire | UI: *Dezvăluie peștera după* |
| flythrough | zbor (prin peșteră) | |
| orbit | rotire în jurul peșterii | |
| still | imagine statică | |
| frame / frame rate | cadru / cadre pe secundă | |
| cut-away / footprint | decupaj / contur | UI: *Marginea decupajului*, *Contur* |

## UI strings that clash with this list

Quoted as the UI shows them in the documentation; left as they are for now:

- *Arată-le în Object Browser* (`Quality_ShowInBrowser`) — the panel is *Navigator obiecte*.
- *Activează cârlige de script* (`Pref_ScriptHooks`) — prose keeps *hook*.
