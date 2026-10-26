import urllib.request
import json

headers = {'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)'}

types = ['ALL', 'CDKT', 'KQKD', 'LCTT', 'BS', 'IS', 'CF']
for t in types:
    url = f'https://apiweb.cafef.vn/api/v1/BCTC/GetReportSummary?symbol=AGR&pageIndex=1&pageSize=8&reportType={t}&TypeTime=QUY'
    try:
        req = urllib.request.Request(url, headers=headers)
        with urllib.request.urlopen(req, timeout=10) as resp:
            data = json.loads(resp.read().decode('utf-8'))
            val = data.get('value', {})
            if isinstance(val, dict):
                print(f"GetReportSummary reportType={t}: success={data.get('isSuccess')} count={val.get('count')} reports={len(val.get('reports', []))} headers={len(val.get('headers', []))}")
                if val.get('reports'):
                    print(f"   sample report: {val.get('reports')[0].get('Name')}")
            else:
                print(f"GetReportSummary reportType={t}: value is {type(val)}")
    except Exception as e:
        print(f"Error {t}: {e}")
