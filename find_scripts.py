with open('find_agr_api.py', 'r') as f:
    pass

import urllib.request
import re

headers = {
    'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36'
}

url = 'https://cafef.vn/du-lieu/hose/agr-tai-chinh.chn'
req = urllib.request.Request(url, headers=headers)
with urllib.request.urlopen(req, timeout=15) as resp:
    html = resp.read().decode('utf-8', errors='ignore')

# Search for all script src tags
scripts = re.findall(r'<script[^>]+src=["\']([^"\']+)["\']', html)
for s in scripts:
    if 'bctc' in s.lower() or 'finance' in s.lower() or 'taichinh' in s.lower() or 'data' in s.lower():
        print("Script:", s)

# Let's also check inline scripts
inline = re.findall(r'<script\b[^>]*>(.*?)</script>', html, re.DOTALL)
for i, s in enumerate(inline):
    if 'GetReport' in s or 'apiweb' in s or 'symbol' in s:
        print(f"\n--- Inline Script {i} ---")
        print(s[:1000])
