import urllib.request
import re

headers = {
    'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36'
}

url = 'https://cafef.vn/du-lieu/hose/agr-tai-chinh.chn'
req = urllib.request.Request(url, headers=headers)
with urllib.request.urlopen(req, timeout=15) as resp:
    html = resp.read().decode('utf-8', errors='ignore')

inline = re.findall(r'<script\b[^>]*>(.*?)</script>', html, re.DOTALL)
s55 = inline[55]

# Find all occurrences of "fetch", "ajax", "apiweb", "url"
for line in s55.split('\n'):
    if any(k in line for k in ['http', 'api', 'url', 'fetch', 'ajax', 'GetReport']):
        print(line.strip())
