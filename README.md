# Campus Navigator — CSULB

**CECS 427 Dynamic Networks · Group Project**

Campus Navigator models the California State University, Long Beach campus as a weighted network.
Pick two places and the app draws the shortest walk **along the real sidewalks**, on top of either a
retro "region map" rendering of the real campus or the official CSULB campus map. Close a stretch of
sidewalk (construction, an event, a spill) and the app immediately finds a new route, tells you how
much longer the detour is, or tells you that a place has been cut off entirely.

The same code runs as a **web app** (ASP.NET Core Blazor) and as a **native app** on Windows, Android, iOS and
macOS (.NET MAUI Blazor Hybrid).

**Live web app:** <https://csulb-campus-navigator.azurewebsites.net> (Azure App Service, free tier: the first visit after a quiet period takes a few seconds while it wakes up).

## Architecture (MVVM)

| Layer | Code | Job |
|---|---|---|
| **Model** | `Graph/` (`CampusGraph`, `PathFinder`, `Directions`, `CampusMap`) | The network and the algorithms. Plain C#, no UI |
| **ViewModel** | `ViewModels/NavigatorViewModel.cs` | What the screen shows (A, B, route, detour, closures, stats) and the actions (`SelectPlace`, `ToggleEdge`, `CloseRandom`, `ReopenAll`...) |
| **View** | `Pages/Home.razor`, `CampusBackdrop.razor`, `wwwroot/mapview.js` | Draws the ViewModel and forwards taps to it |

The web and MAUI hosts register the Model and ViewModel with `services.AddCampusNavigator()`. The ViewModel is
*scoped*, so every web visitor has their own copy of the graph and their closures never affect anyone else.
Diagrams and a plain-language walkthrough: [docs/architecture.md](docs/architecture.md) (images in [docs/images/](docs/images/)).

---

## Network perspective

| Concept | In this app |
|---|---|
| **Nodes (V)** | 118 **places** (every building code on the official map, parking lots and structures, food, landmarks, housing) + 1,320 hidden **sidewalk junctions** |
| **Edges (E)** | 2,184 undirected **sidewalk segments** between junctions, plus one short "door" link from each place to its nearest sidewalk |
| **Weights w(e)** | Real walking length of the segment in metres (from OpenStreetMap geometry) |
| **Dynamic change** | Users close or reopen segments at runtime. The network changes and routes are recomputed instantly |

Why junctions? If only buildings were nodes, an edge would have to stand for a whole walk between two buildings.
Routes would then be forced through other buildings' doors (31% longer than reality in our tests), and several
"edges" would share the same physical sidewalk, so closing one wouldn't really close the path. With junctions,
each edge *is* a real piece of sidewalk: Dijkstra finds the true shortest walk, and a closure is physical. Junctions
stay invisible in the UI; you still only pick and see places.

### Algorithms (all in `DynamicNetworkProj.Shared/Graph/`)

* **Dijkstra's algorithm** (`PathFinder.Dijkstra`): weighted shortest path (minimum walking distance) with a binary-heap
  priority queue, O((V + E) log V). Closed edges are skipped during relaxation.
* **Breadth-first search** (`PathFinder.Bfs`): unweighted shortest path (fewest segments). It is shown next to Dijkstra
  to illustrate that the fewest hops is not the shortest distance.
* **Connected components** (`ConnectedComponents`, `PlaceComponents`): when closures split the campus, the app
  reports how many disconnected parts contain places.
* **Bridges** (Tarjan's low-link algorithm, O(V + E)) and **critical bridges** (`CriticalBridges`): sidewalk segments
  whose closure would cut at least one place off from the rest. This connects to network resilience and to bridges/local
  bridges from class.
* **Turn-by-turn directions** (`Directions.Build`): merges route pieces with a similar heading into legs and names
  each leg by its nearest landmark.

---

## Features

* Choose start (A) and destination (B) from the dropdowns, or tap places on the map.
* **Shortest walk (Dijkstra)** / **Fewest segments (BFS)** toggle. Distance, time, turns and segments are shown for both, so they can be compared.
* Distance, walking time (80 m/min) and turn-by-turn directions; the map flies to the route.
* **Tap any walkway to close or reopen that stretch.** Closed stretches get red dashed lines and ✕ signs.
* **Close a path on my route** closes the longest segment of the current route; **Random closures ×6** simulates several sites at once.
* Detour report compared with the normal route; "No route!" with the number of disconnected parts when a place is cut off.
* Overlays: nodes explored by the search, and critical bridges.
* **Two map layers:**
  * **Retro map**: real OpenStreetMap buildings, lawns, lots, fields and sidewalks styled like a retro game region map
    (the campus as an island in a scan-line sea, terrain bands, glossy place markers, pixel font).
  * **Official map**: the official CSULB campus map, georeferenced and warped so it lines up with real GPS coordinates.
* Pan (drag), zoom (wheel / pinch / buttons); building codes appear when zoomed in.
* Responsive layout for phones (map on top, controls below); light and dark panels.

---

## Project structure

```
DynamicNetworkProj.slnx
├── DynamicNetworkProj.Shared/        ← all app logic and UI (shared by web + native)
│   ├── Data/campus.json              ← the network: places, junctions, sidewalk segments (generated)
│   ├── Data/campus-map.json          ← background map layers as SVG paths (generated)
│   ├── wwwroot/maps/csulb-official.jpg ← official map, warped to real coordinates (generated)
│   ├── wwwroot/mapview.js            ← client-side pan / zoom / pinch
│   ├── Graph/CampusGraph.cs          ← graph model, JSON loading, projection to metres
│   ├── Graph/PathFinder.cs           ← Dijkstra, BFS, components, bridges
│   ├── Graph/Directions.cs           ← turn-by-turn directions
│   ├── Graph/CampusMap.cs            ← loads the background layers
│   ├── ViewModels/NavigatorViewModel.cs ← MVVM ViewModel: screen state + commands
│   ├── ViewModels/ViewModelBase.cs   ← INotifyPropertyChanged helper
│   ├── ViewModels/ServiceCollectionExtensions.cs ← AddCampusNavigator() for the hosts
│   ├── Pages/Home.razor(.css)        ← View: SVG map and controls bound to the ViewModel
│   └── Pages/CampusBackdrop.razor    ← static retro / official map background
├── DynamicNetworkProj.Web/           ← ASP.NET Core host (web app)
├── DynamicNetworkProj/               ← .NET MAUI host (Windows / Android / iOS / macOS)
├── DynamicNetworkProj.Tests/         ← xUnit tests (Model + ViewModel)
├── deploy/azure-deploy.ps1           ← one-command deploy to Azure App Service
├── docs/
│   ├── architecture.md               ← architecture + UML class diagram (Mermaid)
│   └── images/                       ← PNG/SVG exports for the report and slides
└── tools/
    ├── build_campus_data.py          ← builds all generated data from the sources below
    ├── export_diagrams.py            ← re-exports docs/images from docs/architecture.md
    ├── osm_cache/                    ← raw OpenStreetMap extracts used by the script
    └── reference/csulb-campus-map.pdf ← official campus map (rev. 8.18.26)
```

---

## Installation

**Requirements**

* [.NET 10 SDK](https://dotnet.microsoft.com/download) (10.0.100 or newer). This is all you need for the web app and the tests.
* For native apps only: the .NET MAUI workloads (`dotnet workload install maui`), or Visual Studio with the
  ".NET Multi-platform App UI development" workload. Android needs the Android SDK/emulator; iOS/macOS need a Mac with Xcode.
* Internet access is only needed for the pixel font (Google Fonts); the app falls back to a monospace font offline.
* Optional, to regenerate the data: Python 3.10+ with `numpy`, `scipy`, `Pillow` and `pymupdf`
  (`pip install numpy scipy pillow pymupdf`).

No third-party NuGet packages are used by the app itself. The tests use xUnit.

## Running

**Web app** (any OS):

```powershell
dotnet run --project DynamicNetworkProj.Web --launch-profile http
```

Then open <http://localhost:5018>.

**Windows desktop app**:

```powershell
dotnet build DynamicNetworkProj -t:Run -f net10.0-windows10.0.19041.0
```

**Android** (start an emulator or plug in a device first):

```powershell
dotnet build DynamicNetworkProj -t:Run -f net10.0-android
```

In Visual Studio you can instead set `DynamicNetworkProj` (native) or `DynamicNetworkProj.Web` as the startup project,
pick a target and press F5.

## Testing

```powershell
dotnet test DynamicNetworkProj.Tests
```

The 34 automated tests cover:

* **Hand-checkable small graphs:** Dijkstra and BFS choose different routes, closing an edge forces a detour,
  reopening restores the route, closing a bridge disconnects the graph, start = end, bridge detection before and
  after a closure, door links are not counted as critical bridges, and directions merge straight stretches and split at turns.
* **The real CSULB data:** the official building codes are present; the network is connected; every place hangs off a
  short door link; every edge's stored length matches its drawn geometry. Across pairs of places, Dijkstra is never longer
  than BFS and never shorter than the straight line. Library → Pyramid is a realistic walk (≤ 1.45× the straight line), and
  routes are symmetric. Closing each segment of a route yields a valid, never-shorter detour, and closing a critical bridge
  really cuts places off.
* **The ViewModel (screen behaviour, no browser):** tapping places sets A, then B, then starts over; swap keeps the
  distance; **Close a path on my route** reports a detour and the baseline stays the normal route; **Reopen all** restores
  it; random closures never close a building entrance; closing a place's only entrance shows "no route" and a split
  campus; BFS uses no more segments than Dijkstra; the View is notified of changes and asked to zoom to new routes.

### Manual test scenarios (good for the demo)

| # | Scenario | Expected result |
|---|---|---|
| 1 | University Library → Walter Pyramid, Dijkstra | ≈1.36 km, ≈17 min, route up the west side of campus |
| 2 | Same, press **Close a path on my route** 3× | ✕ signs appear; new route drawn; small detour (parallel walkways exist) |
| 3 | Horn Center → Engineering and Computer Science, then switch to **Fewest segments (BFS)** | Fewer segments but a longer walk |
| 4 | Tick **Highlight critical bridges**, route to a place behind an orange segment, tap that segment | "No route!", campus split into 2 parts |
| 5 | **Random closures ×6** a few times, then **Reopen all** | Route adapts or reports no route; reopening restores the normal route |
| 6 | Switch **Retro map** ↔ **Official map**, zoom in | The graph lines up with the official building labels |

---

## Deploying to Azure

The web app is Blazor Server, so it runs on **Azure App Service** (Linux, .NET 10). The free **F1** tier works, but it
sleeps when nobody has used it for a while, so the first visit takes a few seconds; open it before a demo. With
Azure for Students credit, **B1** stays awake.

1. Install the [Azure CLI](https://aka.ms/installazurecliwindows) and sign in:
   ```powershell
   az login
   ```
2. Deploy. The app name becomes `https://<name>.azurewebsites.net`, so it must be unique. Azure for Students only
   allows certain regions; the script defaults to `westus`.
   ```powershell
   ./deploy/azure-deploy.ps1 -AppName csulb-campus-navigator
   ```

The script publishes a Release build, creates the resource group, App Service plan and web app (only the first time),
turns on **WebSockets** and **session affinity** (both needed by Blazor Server) plus HTTPS-only, and uploads the build.
Run the same command again to redeploy after changes. To remove everything afterwards:

```powershell
az group delete --name campus-navigator-rg
```

## How the data is built (`tools/build_campus_data.py`)

1. **Official map → places.** Building codes and label positions are extracted from the vector PDF. The map is
   **georeferenced** with a smoothed thin-plate spline fitted to 76 control points (labels ↔ real OSM building centroids),
   tuned by leave-one-out validation (≈13 m typical error, the precision of label placement). Each label is snapped onto
   the real building footprint it sits on.
2. **OpenStreetMap → sidewalks.** All footways, paths, steps and service lanes on campus are joined at shared points.
   Dead-end stubs are trimmed, and chains are contracted so the remaining vertices are real intersections.
3. Each place is linked to its nearest sidewalk by a short door edge, and the result is checked to be connected.
4. Background layers (buildings, lawns, lots, fields, water, sidewalks) are simplified and written as SVG path data.
   The official map image is warped into the same coordinates.

```powershell
python tools/build_campus_data.py            # rebuild from the cached OSM data
python tools/build_campus_data.py --fetch    # refresh OSM data from the Overpass API first
```

To add a place, add it to `OFFICIAL`, `EXTRA_LABELS` or `OSM_POIS` in the script and rerun it. `campus.json` is plain
JSON (`nodes` with `id/name/type/lat/lon`, `edges` with `from/to/distance/kind/path/closed`) and can also be loaded
from any other source with `CampusGraph.LoadJson(...)`.

---

## Limitations and possible improvements

* Sidewalk data comes from OpenStreetMap volunteers; a missing or extra path there changes routes here.
  Construction areas (e.g. the USU rebuild) are not removed automatically.
* Places connect at their nearest sidewalk point, not at real door locations.
* The official map is an illustration, not a survey; after warping, some labels are still off by 10–25 m.
* Accessibility (stairs vs. ramps, elevators) is not modelled yet; OSM `steps` edges could be excluded for an
  "accessible route" mode.
* Closures are per user and not saved. A shared real-time closure feed would make it a live system.
* Walking time uses a constant speed (80 m/min).

---

## References and credits

* **Map data**: walkways, building footprints and land use © [OpenStreetMap contributors](https://www.openstreetmap.org/copyright),
  available under the Open Database License (ODbL). Retrieved via the Overpass API on 2026-11-30.
* **Official campus map**: California State University, Long Beach, *Campus Map* (rev. 8.18.26). Used for building codes and
  names and shown as a reference layer for this educational project.
* **Frameworks / libraries**: [.NET 10 / ASP.NET Core Blazor](https://learn.microsoft.com/aspnet/core/blazor/),
  [.NET MAUI Blazor Hybrid](https://learn.microsoft.com/aspnet/core/blazor/hybrid/), [Bootstrap 5](https://getbootstrap.com/)
  (from the project template), [xUnit](https://xunit.net/); data tooling: NumPy, SciPy (`RBFInterpolator`), Pillow, PyMuPDF.
* **Font**: [Silkscreen](https://fonts.google.com/specimen/Silkscreen) by Jason Kottke (SIL Open Font License), via Google Fonts.
* **Algorithms**: E. W. Dijkstra, "A note on two problems in connexion with graphs," *Numerische Mathematik* 1 (1959);
  R. E. Tarjan, "A note on finding the bridges of a graph," *Information Processing Letters* 2 (1974);
  D. Easley & J. Kleinberg, *Networks, Crowds, and Markets* (2010), ch. 2–3 (paths, connectivity, bridges);
  J. Duchon, thin-plate splines (1977), used for georeferencing.
* **Visual style**: inspired by retro handheld-game "region map" fan art shared by the team; all artwork is drawn in code.
* **Project scaffold**: Microsoft ".NET MAUI Blazor Hybrid and Web App" template.
* **AI assistance**: parts of the code, data pipeline and documentation were drafted with Claude (Anthropic) and reviewed by the team.

---

## Team contributions

| Member | Principal contributions |
|---|---|
| _Name 1_ | _e.g. graph model and data loading_ |
| _Name 2_ | _e.g. Dijkstra / BFS / bridges implementation_ |
| _Name 3_ | _e.g. campus data pipeline (OSM + official map georeferencing)_ |
| _Name 4_ | _e.g. map UI, retro styling and interaction_ |
| _Name 5_ | _e.g. testing and test scenarios_ |
| _Name 6_ | _e.g. report, presentation, native builds_ |
