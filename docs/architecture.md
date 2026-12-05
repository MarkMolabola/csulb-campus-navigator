# Campus Navigator — Architecture

This page documents how Campus Navigator is put together. The diagrams are written in
[Mermaid](https://mermaid.js.org/), which GitHub renders directly; PNG/SVG copies for the report and slides
are in [`images/`](images/) (regenerate them with `python tools/export_diagrams.py`, see the end of this page).

## In plain words

The app follows **MVVM** (Model, View, ViewModel) and has four layers, each with one job:

```
 DATA        campus.json, campus-map.json, official map image
   ↓         made once, offline, by a Python script (OpenStreetMap + the official CSULB map)
 MODEL       CampusGraph + PathFinder + Directions
   ↓         the network and the algorithms (Dijkstra, BFS, bridges); plain C#, no UI
 VIEWMODEL   NavigatorViewModel
   ↓         what the screen shows (A, B, route, closures, stats) and what the user can do
 VIEW        Home.razor (+ CampusBackdrop, mapview.js)
             draws the ViewModel and forwards taps and clicks to it
```

The **hosts** (web server, MAUI app) only open the View, so the browser and the native apps run identical code.

**One click, start to finish:** you tap the Library, then the Pyramid → the View calls `vm.SelectPlace(id)` →
the ViewModel asks `PathFinder.Dijkstra` for the route and builds the directions → it raises `PropertyChanged` →
the View redraws the gold route and the turn list. **Closing a path** is the same loop: `vm.ToggleEdge(edge)` sets
`Closed = true`, Dijkstra skips that edge, and the ViewModel compares against the all-open route to report the detour.

| Layer | Knows about | Does not know about | Tested by |
|---|---|---|---|
| Model | nodes, edges, algorithms | screens, users | `PathFinderTests`, `CampusDataTests` |
| ViewModel | the Model, what the user selected | HTML, SVG, JavaScript | `NavigatorViewModelTests` |
| View | the ViewModel, drawing | how routes are computed | manual demo (browser) |

## 1. Software architecture

![Software architecture](images/architecture.png)

```mermaid
flowchart TB
    subgraph Hosts["1 · Hosts: thin start-up projects"]
        direction LR
        WEB["Web host, Blazor Server<br/>deployed on Azure App Service"]
        MAUI["Native host, .NET MAUI<br/>Windows, Android, iOS, macOS"]
    end
    subgraph View["2 · View: Blazor components"]
        direction LR
        HOME["Home.razor<br/>draws the ViewModel"]
        BACK["CampusBackdrop.razor<br/>static map layers"]
        JS["mapview.js<br/>pan, zoom, pinch"]
    end
    subgraph VMs["3 · ViewModel"]
        direction LR
        NVM["NavigatorViewModel<br/>state + commands"]
        VMB["ViewModelBase<br/>INotifyPropertyChanged"]
    end
    subgraph Model["4 · Model: plain C#, no UI"]
        direction LR
        G["CampusGraph<br/>graph model"]
        PF["PathFinder<br/>Dijkstra, BFS, bridges"]
        DIR["Directions<br/>turn-by-turn"]
        CM["CampusMap<br/>map layers"]
    end
    subgraph Data["5 · Embedded data"]
        direction LR
        CJ[("campus.json<br/>nodes + edges")]
        MJ[("campus-map.json<br/>SVG layers")]
        IMG[("csulb-official.jpg<br/>official map")]
    end
    subgraph Build["Offline data build"]
        direction TB
        OSM[("OpenStreetMap")]
        PDF[("Official map PDF")]
        PY["build_campus_data.py"]
    end
    TESTS["DynamicNetworkProj.Tests<br/>xUnit, 32 tests"]

    Hosts -- "open the same UI" --> View
    View -- "binds to, sends commands ⬇<br/>PropertyChanged ⬆" --> VMs
    VMs -- "calls" --> Model
    Model -- "loads" --> Data
    OSM --> PY
    PDF --> PY
    Build -- "generates" --> Data
    TESTS -. "tests" .-> VMs
    TESTS -. "tests" .-> Model

    classDef host fill:#F1EFE8,stroke:#5F5E5A,color:#2C2C2A
    classDef ui fill:#EEEDFE,stroke:#534AB7,color:#26215C
    classDef vm fill:#FBEAF0,stroke:#993556,color:#4B1528
    classDef domain fill:#E1F5EE,stroke:#0F6E56,color:#04342C
    classDef data fill:#FAEEDA,stroke:#854F0B,color:#412402
    classDef build fill:#F1EFE8,stroke:#888780,color:#2C2C2A
    class WEB,MAUI host
    class BACK,HOME,JS ui
    class NVM,VMB vm
    class G,PF,DIR,CM domain
    class CJ,MJ,IMG data
    class OSM,PY,PDF,TESTS build
```

**How to read it**

* Layers 2–5 all live in the `DynamicNetworkProj.Shared` project.
* **Hosts** only start the app. The web host serves the UI over Blazor Server (on Azure App Service); the MAUI
  host shows the same components in a native BlazorWebView. Both register the ViewModel with
  `services.AddCampusNavigator()`.
* **View:** `Home.razor` contains markup and drawing helpers only. Every button calls a ViewModel command and every
  value it shows is a ViewModel property. `CampusBackdrop.razor` draws the static background once; `mapview.js`
  handles pan/zoom in the browser so dragging never waits for the server.
* **ViewModel:** `NavigatorViewModel` holds the selections (A, B, algorithm, layer) and the results (route,
  baseline, directions, explored nodes, critical bridges), and exposes commands (`SelectPlace`, `Swap`,
  `ToggleEdge`, `CloseLongestOnRoute`, `CloseRandom`, `ReopenAll`). It implements `INotifyPropertyChanged`; the
  View subscribes and calls `StateHasChanged`. It is registered as *scoped*, so each web visitor has their own
  graph and closures.
* **Model:** plain C# classes with no UI code. The ViewModel flips `CampusEdge.Closed`, calls `PathFinder`, and
  exposes the returned `RouteResult`.
* **Data:** generated offline by `build_campus_data.py` from OpenStreetMap and the official campus map, then
  embedded in the Shared library, so web and native load identical data.

## 2. UML class diagram

Read it top to bottom: **View** (top row) → **ViewModel** (middle) → **Model** (bottom). Arrows only point down a layer:
the View binds to the ViewModel, and the ViewModel calls the Model. `NavigatorViewModel` inherits `PropertyChanged`
from a small `ViewModelBase` class (`INotifyPropertyChanged`), left out of the picture to keep it simple.
The Model is drawn in two rows: the classes the ViewModel uses directly, then the data they create or contain.
Links inside a row are shown as typed members instead of arrows: `PathFinder` methods take the `CampusGraph g`,
each `CampusEdge` stores its two end nodes in `From`/`To` and its shape as `List<MapPoint> Geometry`, and a
`DirectionStep` names its `CampusNode Landmark`.

![UML class diagram](images/uml-class-diagram.png)

```mermaid
classDiagram
    direction TB
    namespace View {
        class Home {
            <<View>>
            -NavigatorViewModel VM
            -CampusBackdrop backdrop
            -OnViewModelChanged()
            -Zoom(factor)
            -FitAll()
        }
        class CampusBackdrop {
            <<View>>
            +CampusMap Map
            #ShouldRender() bool
        }
    }
    namespace ViewModel {
        class NavigatorViewModel {
            <<ViewModel>>
            +event PropertyChanged
            +string StartId
            +string EndId
            +RouteAlgorithm Algorithm
            +string Layer
            +RouteResult Route
            +RouteResult Baseline
            +List~DirectionStep~ Steps
            +double DetourMeters
            +int PlaceParts
            +event FrameRouteRequested
            +SelectPlace(id)
            +Swap()
            +ToggleEdge(edge)
            +CloseLongestOnRoute() CampusEdge
            +CloseRandom(n)
            +ReopenAll()
        }
    }
    namespace Model {
        class CampusGraph {
            +Nodes
            +Edges
            +Places
            +int ClosedCount
            +Node(id) CampusNode
            +Edge(a, b) CampusEdge
            +OpenEdges(id) IEnumerable~CampusEdge~
            +AddEdge(from, to, length, geometry) CampusEdge
            +OpenAll()
            +LoadEmbedded()$ CampusGraph
        }
        class CampusNode {
            +string Id
            +string Name
            +string Type
            +double X
            +double Y
            +bool IsJunction
        }
        class CampusEdge {
            +string From
            +string To
            +double Length
            +string Kind
            +bool Closed
            +List~MapPoint~ Geometry
            +Other(id) string
            +Midpoint() MapPoint
        }
        class PathFinder {
            <<static>>
            +FindRoute(g, start, end, algo)$ RouteResult
            +Dijkstra(g, start, end)$ RouteResult
            +Bfs(g, start, end)$ RouteResult
            +Bridges(g)$ HashSet~string~
            +CriticalBridges(g)$ HashSet~string~
            +PlaceComponents(g)$ int
        }
        class RouteResult {
            +bool Found
            +List~string~ Path
            +double Distance
            +int Hops
            +List~string~ Explored
        }
        class RouteAlgorithm {
            <<enumeration>>
            Dijkstra
            Bfs
        }
        class CampusMap {
            +double MinX
            +double MinY
            +double MaxX
            +double MaxY
            +Dictionary~string,string~ Layers
            +Layer(name) string
            +LoadEmbedded()$ CampusMap
        }
        class Directions {
            <<static>>
            +Build(line, places, exclude)$ List~DirectionStep~
        }
        class MapPoint {
            <<record struct>>
            +double X
            +double Y
        }
        class DirectionStep {
            <<record>>
            +string Heading
            +double Meters
            +CampusNode Landmark
        }
    }
    Home --> NavigatorViewModel : binds to
    NavigatorViewModel --> CampusGraph
    NavigatorViewModel ..> PathFinder : calls
    NavigatorViewModel --> RouteResult : route, baseline
    NavigatorViewModel ..> RouteAlgorithm
    NavigatorViewModel --> CampusMap
    NavigatorViewModel ..> Directions : calls
    CampusGraph *-- CampusNode : 1438 nodes
    CampusGraph *-- CampusEdge : 2302 edges
    PathFinder ..> RouteResult : creates
    Directions ..> MapPoint : route line
    Directions ..> DirectionStep : creates
```

**Notation**

| Symbol | Meaning | Example |
|---|---|---|
| Filled diamond `*--` | Composition: the whole owns its parts | `CampusGraph` owns 1,438 nodes (118 places + 1,320 junctions) and 2,302 edges (2,184 sidewalk segments + 118 door links) |
| Solid arrow `-->` | Association: a lasting reference | `NavigatorViewModel` keeps its `CampusGraph` and the current `RouteResult` |
| Dashed arrow `..>` | Dependency: used temporarily | `NavigatorViewModel` calls `PathFinder`, which creates a `RouteResult` |
| `$` / `<<static>>` | Static member / static class | `PathFinder` and `Directions` are stateless algorithm classes |
| `+` `-` `#` | public / private / protected | the ViewModel's state is public (read by the View); `Home` keeps only private drawing state |

## Regenerating the images

The PNG and SVG files in `images/` are rendered from the two Mermaid blocks above, so edit this file and re-export:

```powershell
python tools/export_diagrams.py
```

Then open <http://localhost:5056/diagrams.html>. The page renders both diagrams and saves
`architecture.(png|svg)` and `uml-class-diagram.(png|svg)` into `docs/images/`. Stop the script with Ctrl+C when it reports both saved.
