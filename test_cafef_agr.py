import urllib.request
import json

headers = {'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)'}
endpoints = [
    ('BS', 'v2/BCTC/GetReportCDKT', 'ALL'),
    ('IS', 'v1/BCTC/GetReportDetail', 'KQKD'),
    ('CF', 'v2/BCTC/GetReportLCTT', 'ALL')
]

for st, ep, rt in endpoints:
    url = f'https://apiweb.cafef.vn/api/{ep}?symbol=AGR&pageIndex=1&pageSize=8&reportType={rt}&TypeTime=QUY'
    try:
        req = urllib.request.Request(url, headers=headers)
        with urllib.request.urlopen(req, timeout=10) as resp:
            data = json.loads(resp.read().decode('utf-8'))
            print(f"{st} ({url}):")
            print(f"  isSuccess: {data.get('isSuccess')}")
            val = data.get('value')
            if isinstance(val, dict):
                print(f"  count: {val.get('count')}")
                print(f"  reports count: {len(val.get('reports', []))}")
                print(f"  headers count: {len(val.get('headers', []))}")
                if val.get('headers'):
                    print(f"  sample header: {val.get('headers')[0]}")
                if val.get('reports'):
                    print(f"  sample report keys: {list(val.get('reports')[0].keys())}")
                    print(f"  sample report: {val.get('reports')[0].get('Name')} | {val.get('reports')[0].get('Code')}")
            else:
                print(f"  value: {val}")
    except Exception as e:
        print(f"{st}: Error: {e}")
