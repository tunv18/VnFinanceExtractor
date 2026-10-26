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

# Search for getDataReportSummary implementation
match = re.search(r'getDataReportSummary\s*[:=]\s*function\s*\([^\)]*\)\s*\{([^}]+)\}', html)
if match:
    print("Found getDataReportSummary:", match.group(0)[:1000])
else:
    # search for api calls
    for line in html.split('\n'):
        if 'http' in line or 'api' in line or 'fetch' in line or 'ajax' in line:
            print("Line:", line.strip()[:200])
