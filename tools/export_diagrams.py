"""
Exports the Mermaid diagrams in docs/architecture.md to PNG and SVG files in docs/images/.

Run:    python tools/export_diagrams.py
Then open http://localhost:5056/diagrams.html in a browser. The page renders the diagrams with Mermaid
and posts the images back to this little server, which writes them to docs/images/. Ctrl+C to stop.
"""
import http.server
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))
DOCS = os.path.normpath(os.path.join(HERE, "..", "docs"))
IMAGES = os.path.join(DOCS, "images")
PORT = 5056
SAFE_NAME = re.compile(r"^[a-z0-9-]+\.(png|svg)$")


class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=DOCS, **kwargs)

    def do_POST(self):
        name = self.path.removeprefix("/save/")
        if not self.path.startswith("/save/") or not SAFE_NAME.match(name):
            self.send_error(400, "expected /save/<name>.png|svg")
            return
        length = int(self.headers.get("Content-Length", 0))
        if length <= 0 or length > 20_000_000:
            self.send_error(400, "bad body size")
            return
        os.makedirs(IMAGES, exist_ok=True)
        with open(os.path.join(IMAGES, name), "wb") as f:
            f.write(self.rfile.read(length))
        print(f"saved docs/images/{name} ({length // 1024} KB)", flush=True)
        self.send_response(204)
        self.end_headers()


if __name__ == "__main__":
    server = http.server.ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
    print(f"Open http://localhost:{PORT}/diagrams.html to export (Ctrl+C to stop)", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
