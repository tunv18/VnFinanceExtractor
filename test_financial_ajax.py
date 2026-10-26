import urllib.request

headers = {
    'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36',
    'Referer': 'https://cafef.vn/du-lieu/hose/agr-tai-chinh.chn'
}

tabs = ['tongquat', 'candoi', 'ketqua', 'luuchuyen']
for t in tabs:
    url = f'https://cafef.vn/du-lieu/Ajax/FinancialAjax.aspx?isBank=false&isInsurance=false&tab={t}&symbol=agr'
    try:
        req = urllib.request.Request(url, headers=headers)
        with urllib.request.urlopen(req, timeout=15) as resp:
            content = resp.read().decode('utf-8', errors='ignore')
            print(f"Tab {t}: length={len(content)}")
            # print first 500 chars
            print(content[:500])
            print("="*40)
    except Exception as e:
        print(f"Tab {t} error: {e}")
