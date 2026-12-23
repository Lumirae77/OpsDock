from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
html = Path(__file__).with_name('BrowserQA.html').read_bytes()
class QA(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path != '/BrowserQA.html' or self.headers.get('Host') != '127.0.0.1:8765':
            self.send_error(404); return
        self.send_response(200)
        self.send_header('Content-Type','text/html; charset=utf-8')
        self.send_header('Content-Security-Policy',"default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
        self.send_header('Cache-Control','no-store'); self.send_header('Content-Length',str(len(html))); self.end_headers(); self.wfile.write(html)
    def log_message(self,*args): pass
print('QA only: http://127.0.0.1:8765/BrowserQA.html', flush=True)
HTTPServer(('127.0.0.1',8765),QA).serve_forever()
