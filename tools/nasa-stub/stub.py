"""Tiny offline stand-in for api.nasa.gov (DONKI + NeoWs) used for local/E2E testing.
Run: python3 stub.py [port]   then set Nasa__BaseUrl=http://localhost:<port>/
Every request bumps a 'generation'; from generation >= 4 the CME gets a revised analysis (tests dedup/revision)."""
import json, sys, datetime as dt
from http.server import BaseHTTPRequestHandler, HTTPServer
from urllib.parse import urlparse, parse_qs

now = dt.datetime.now(dt.timezone.utc).replace(second=0, microsecond=0)
def t(hours): return (now + dt.timedelta(hours=hours)).strftime("%Y-%m-%dT%H:%MZ")
gen = {"n": 0}

def flr():
    return [
        {"flrID": f"{t(-30)[:16]}-FLR-001", "instruments": [{"displayName": "GOES-P: EXIS 1.0-8.0"}], "beginTime": t(-30), "peakTime": t(-29.7), "endTime": t(-29.2),
         "classType": "X2.3", "sourceLocation": "S18W22", "activeRegionNum": 14366, "linkedEvents": [{"activityID": f"{t(-29.5)[:16]}-CME-001"}], "link": "https://webtools.ccmc.gsfc.nasa.gov/DONKI/view/FLR/1/"},
        {"flrID": f"{t(-10)[:16]}-FLR-001", "beginTime": t(-10), "peakTime": t(-9.8), "endTime": t(-9.5),
         "classType": "M1.4", "sourceLocation": "N10E40", "activeRegionNum": 14370, "linkedEvents": None, "link": "https://webtools.ccmc.gsfc.nasa.gov/DONKI/view/FLR/2/"},
    ]

def cme():
    speed = 1350 if gen["n"] < 4 else 1720
    return [{
        "activityID": f"{t(-29.5)[:16]}-CME-001", "startTime": t(-29.5), "sourceLocation": "S18W22", "activeRegionNum": 14366,
        "note": "Halo CME following X2.3 flare.", "link": "https://webtools.ccmc.gsfc.nasa.gov/DONKI/view/CME/1/",
        "cmeAnalyses": [{"time21_5": t(-28), "latitude": -12, "longitude": 15, "halfAngle": 45, "speed": speed, "type": "O", "isMostAccurate": True,
            "enlilList": [{"modelCompletionTime": t(-27), "isEarthGB": True, "estimatedShockArrivalTime": t(14), "kp_18": 6, "kp_90": 7, "kp_135": 7.67, "kp_180": 8 if gen["n"] >= 4 else None}]}],
        "linkedEvents": [{"activityID": f"{t(-30)[:16]}-FLR-001"}]}]

def gst():
    return [{"gstID": f"{t(-6)[:16]}-GST-001", "startTime": t(-6),
             "allKpIndex": [{"observedTime": t(-6), "kpIndex": 6.33, "source": "NOAA"}, {"observedTime": t(-3), "kpIndex": 7.67, "source": "NOAA"}],
             "linkedEvents": [{"activityID": f"{t(-29.5)[:16]}-CME-001"}], "link": "https://webtools.ccmc.gsfc.nasa.gov/DONKI/view/GST/1/"}]

def neo(i, name, ld, vel, pha, dmin, dmax, h):
    km = ld * 384400
    ts = now + dt.timedelta(hours=h)
    return {"id": str(3000000 + i), "neo_reference_id": str(3000000 + i), "name": name, "nasa_jpl_url": f"https://ssd.jpl.nasa.gov/tools/sbdb_lookup.html#/?sstr={3000000+i}",
            "absolute_magnitude_h": 22.1, "estimated_diameter": {"meters": {"estimated_diameter_min": dmin, "estimated_diameter_max": dmax}},
            "is_potentially_hazardous_asteroid": pha, "is_sentry_object": False,
            "close_approach_data": [{"close_approach_date": ts.strftime("%Y-%m-%d"), "close_approach_date_full": ts.strftime("%Y-%b-%d %H:%M"),
                "epoch_date_close_approach": int(ts.timestamp() * 1000),
                "relative_velocity": {"kilometers_per_second": f"{vel}", "kilometers_per_hour": f"{vel*3600}"},
                "miss_distance": {"astronomical": f"{km/1.496e8}", "lunar": f"{ld}", "kilometers": f"{km}", "miles": f"{km/1.609}"}, "orbiting_body": "Earth"}]}

def feed():
    neos = [neo(1, "(2026 XA1)", 0.42, 18.7, True, 120, 270, 20), neo(2, "(2026 XB)", 0.8, 9.1, False, 8, 18, 40),
            neo(3, "433 Eros-like (2019 QQ)", 12.5, 6.2, True, 300, 680, 70), neo(4, "(2026 XC3)", 3.1, 22.0, False, 30, 60, 100),
            neo(5, "(2025 YZ)", 28.0, 11.5, False, 50, 110, 130), neo(6, "(2026 WD7)", 0.07, 26.4, False, 4, 9, 10)]
    days = {}
    for n in neos: days.setdefault(n["close_approach_data"][0]["close_approach_date"], []).append(n)
    return {"element_count": len(neos), "near_earth_objects": days}

class H(BaseHTTPRequestHandler):
    def do_GET(self):
        gen["n"] += 1
        u = urlparse(self.path); q = parse_qs(u.query)
        if "api_key" not in q: return self.send(403, {"error": "missing api_key"})
        p = u.path
        body = {"/DONKI/FLR": flr, "/DONKI/CME": cme, "/DONKI/GST": gst, "/neo/rest/v1/feed": feed}.get(p)
        if body: return self.send(200, body())
        if p.startswith("/neo/rest/v1/neo/"):
            return self.send(200, {"id": p.rsplit("/", 1)[1], "orbital_data": {"orbit_class": {"orbit_class_type": "APO", "orbit_class_description": "Near-Earth asteroid orbits which cross the Earth's orbit similar to that of 1862 Apollo"}}})
        self.send(404, {"error": "not found"})
    def send(self, code, obj):
        data = json.dumps(obj).encode()
        self.send_response(code); self.send_header("Content-Type", "application/json"); self.send_header("X-RateLimit-Remaining", "999")
        self.send_header("Content-Length", str(len(data))); self.end_headers(); self.wfile.write(data)
    def log_message(self, *a): pass

HTTPServer(("127.0.0.1", int(sys.argv[1]) if len(sys.argv) > 1 else 9099), H).serve_forever()
