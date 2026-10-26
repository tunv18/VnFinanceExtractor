import urllib.request
import json

headers = {'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)'}

for size in [4, 5, 8]:
    for st, ep, rt in [('BS', 'v2/BCTC/GetReportCDKT', 'ALL'), ('IS', 'v1/BCTC/GetReportDetail', 'KQKD'), ('CF', 'v2/BCTC/GetReportLCTT', 'ALL')]:
        url = f'https://apiweb.cafef.vn/api/{ep}?symbol=AGR&pageIndex=1&pageSize={size}&reportType={rt}&TypeTime=QUY'
        try:
            req = urllib.request.Request(url, headers=headers)
            with urllib.request.urlopen(req, timeout=10) as resp:
                data = json.loads(resp.read().decode('utf-8'))
                val = data.get('value', {})
                if isinstance(val, dict):
                    temps = len(val.get('templace', []))
                    datas = len(val.get('data', []))
                    print(f"pageSize={size} {st}: isSuccess={data.get('isSuccess')} templace={temps} data={datas} val_keys={list(val.keys())}")
                else:
                    print(f"pageSize={size} {st}: value is not dict")
        except Exception as e:
            print(f"pageSize={size} {st}: Error {e}")
