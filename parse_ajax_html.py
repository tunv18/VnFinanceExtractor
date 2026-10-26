import urllib.request
import re

headers = {
    'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36',
    'Referer': 'https://cafef.vn/du-lieu/hose/agr-tai-chinh.chn'
}

url = 'https://cafef.vn/du-lieu/Ajax/FinancialAjax.aspx?isBank=false&isInsurance=false&tab=candoi&symbol=agr'
req = urllib.request.Request(url, headers=headers)
with urllib.request.urlopen(req, timeout=15) as resp:
    html = resp.read().decode('utf-8', errors='ignore')

print("candoi html length:", len(html))

# Find table headers
headers_th = re.findall(r'<th[^>]*>(.*?)</th>', html, re.DOTALL)
print("THs count:", len(headers_th))
for th in headers_th[:15]:
    clean = re.sub(r'<[^>]+>', '', th).strip()
    if clean:
        print("  TH:", clean)

# Find table rows
rows = re.findall(r'<tr[^>]*>(.*?)</tr>', html, re.DOTALL)
print("TRs count:", len(rows))
for r in rows[:10]:
    tds = re.findall(r'<td[^>]*>(.*?)</td>', r, re.DOTALL)
    clean_tds = [re.sub(r'<[^>]+>', '', td).strip() for td in tds]
    if clean_tds:
        print("  Row:", clean_tds[:6])
