import urllib.request
import json

headers = {'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)'}

url = 'https://apiweb.cafef.vn/api/v2/BCTC/GetReportCDKT?symbol=AGR&pageIndex=1&pageSize=4&reportType=ALL&TypeTime=QUY'
req = urllib.request.Request(url, headers=headers)
with urllib.request.urlopen(req, timeout=10) as resp:
    data = json.loads(resp.read().decode('utf-8'))

print("isSuccess:", data.get('isSuccess'))
val = data.get('value', {})
print("value keys:", list(val.keys()))
for k in val.keys():
    v = val[k]
    if isinstance(v, list):
        print(f"  {k} (list len={len(v)}):")
        if v:
            print(f"    first item type={type(v[0])} value={str(v[0])[:200]}")
    else:
        print(f"  {k}: {v}")
