import urllib.request
import re

headers = {
    'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36'
}

url = 'https://cafef.vn/du-lieu/hose/agr-tai-chinh.chn'
req = urllib.request.Request(url, headers=headers)
with urllib.request.urlopen(req, timeout=15) as resp:
    html = resp.read().decode('utf-8', errors='ignore')

print("HTML length:", len(html))
# Find script tags, ajax calls, api endpoints
apis = re.findall(r'https?://[^\s\'"<>]+api[^\s\'"<>]+', html, re.I)
print("Found APIs:", set(apis[:20]))

# Search for ajax or BCTC references
scripts = re.findall(r'[a-zA-Z0-9_\-\.\/]*BCTC[a-zA-Z0-9_\-\.\/\?=&]*', html, re.I)
print("Found BCTC mentions:", set(scripts[:20]))

# Search for reportType or getreport
calls = re.findall(r'GetReport[a-zA-Z0-9_]*', html)
print("Found GetReport calls:", set(calls))
