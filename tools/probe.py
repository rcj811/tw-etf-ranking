"""資料來源探測：在 GitHub Actions 上實際抓取候選網址，把結果存成檔案供分析。"""
import json, os, re, sys, urllib.request, urllib.parse, ssl, gzip, zlib, traceback

OUT = sys.argv[1] if len(sys.argv) > 1 else "probe-out"
os.makedirs(OUT, exist_ok=True)
UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36"
CTX = ssl.create_default_context()
CTX.set_ciphers("DEFAULT:@SECLEVEL=1")
summary = []


def fetch(url, data=None, headers=None, timeout=40):
    h = {"User-Agent": UA, "Accept": "*/*", "Accept-Language": "zh-TW,zh;q=0.9", "Accept-Encoding": "gzip, deflate"}
    if headers: h.update(headers)
    if isinstance(data, dict): data = urllib.parse.urlencode(data).encode()
    elif isinstance(data, str): data = data.encode()
    req = urllib.request.Request(url, data=data, headers=h)
    with urllib.request.urlopen(req, timeout=timeout, context=CTX) as r:
        b = r.read()
        enc = r.headers.get("Content-Encoding", "")
        if enc == "gzip": b = gzip.decompress(b)
        elif enc == "deflate": b = zlib.decompress(b)
        return r.status, dict(r.headers), b


def save(name, url, data=None, headers=None, limit=None):
    try:
        st, hd, b = fetch(url, data, headers)
        path = os.path.join(OUT, name)
        open(path, "wb").write(b if limit is None else b[:limit])
        summary.append(f"OK   {st} {len(b):>9} {hd.get('Content-Type','')[:40]:40} {name} <- {url}")
        return b
    except Exception as e:
        summary.append(f"FAIL {type(e).__name__}: {str(e)[:120]} {name} <- {url}")
        return None


def text(b):
    if b is None: return ""
    for enc in ("utf-8", "big5", "cp950"):
        try: return b.decode(enc)
        except Exception: pass
    return b.decode("utf-8", "ignore")


def grep_endpoints(name, html, base):
    """找出 HTML 與 JS 中的 API / ajax 網址"""
    found = set(re.findall(r"""['"](/[A-Za-z0-9_\-/\.]*(?:api|ajax|rwd|json|Ajax|Api|API)[A-Za-z0-9_\-/\.\?=&]*)['"]""", html))
    found |= set(re.findall(r"""https?://[A-Za-z0-9\.\-]+/[^'"\s<>]*(?:api|ajax|json)[^'"\s<>]*""", html, re.I))
    scripts = re.findall(r'<script[^>]+src="([^"]+)"', html)
    lines = [f"# {name}", "## scripts"] + scripts + ["## endpoints in html"] + sorted(found)
    for s in scripts:
        u = urllib.parse.urljoin(base, s)
        if any(x in u for x in ("jquery", "bootstrap", "gtag", "google", "facebook", "highcharts", "polyfill")): continue
        try:
            js = text(fetch(u)[2])
            eps = set(re.findall(r"""['"`](/[A-Za-z0-9_\-/\.]*(?:api|ajax|rwd|json|Ajax|Api|API|ETFortune)[A-Za-z0-9_\-/\.\?=&{}$]*)['"`]""", js))
            lines += [f"## {u} ({len(js)} chars)"] + sorted(eps)[:300]
        except Exception as e:
            lines.append(f"## {u} FAIL {e}")
    open(os.path.join(OUT, name + ".endpoints.txt"), "w", encoding="utf-8").write("\n".join(lines))


def run(fn):
    try: fn()
    except Exception:
        summary.append("EXC " + traceback.format_exc()[-400:])


# ---- 1. 證交所 e添富 ----
def twse():
    for nm, u in [("twse_products", "https://www.twse.com.tw/zh/ETFortune/products"),
                  ("twse_etfinfo_00981A", "https://www.twse.com.tw/zh/ETFortune/etfInfo/00981A"),
                  ("twse_dividend", "https://www.twse.com.tw/zh/ETFortune/dividendList"),
                  ("twse_index", "https://www.twse.com.tw/zh/ETFortune/index")]:
        b = save(nm + ".html", u)
        if b: grep_endpoints(nm, text(b), u)
    sw = save("twse_openapi_swagger.json", "https://openapi.twse.com.tw/v1/swagger.json")
    if sw:
        paths = [p for p in json.loads(sw).get("paths", {}).keys()]
        open(os.path.join(OUT, "twse_openapi_paths.txt"), "w").write("\n".join(paths))
    save("twse_stock_day_all.json", "https://openapi.twse.com.tw/v1/exchangeReport/STOCK_DAY_ALL", limit=3000)
run(twse)


# ---- 2. 櫃買中心 ----
def tpex():
    sw = save("tpex_swagger.json", "https://www.tpex.org.tw/openapi/swagger.json")
    if sw:
        try:
            paths = list(json.loads(sw).get("paths", {}).keys())
            open(os.path.join(OUT, "tpex_openapi_paths.txt"), "w").write("\n".join(paths))
        except Exception as e: summary.append(f"tpex swagger parse {e}")
    b = save("tpex_etf_page.html", "https://www.tpex.org.tw/zh-tw/product/etf/product/info.html")
    if b: grep_endpoints("tpex_etf_page", text(b), "https://www.tpex.org.tw/")
run(tpex)


# ---- 3. Yahoo Finance 歷史價格（含配息、還原價） ----
def yahoo():
    for c in ["00981A.TW", "0050.TW", "00679B.TWO", "00919.TW"]:
        save(f"yahoo_chart_{c}.json", f"https://query1.finance.yahoo.com/v8/finance/chart/{c}?range=2y&interval=1d&events=div%7Csplit", limit=6000)
    b = save("yahoo_tw_holding_00981A.html", "https://tw.stock.yahoo.com/quote/00981A.TW/holding")
    if b:
        h = text(b)
        i = h.find("台積電")
        open(os.path.join(OUT, "yahoo_tw_holding_snip.txt"), "w", encoding="utf-8").write(h[max(0, i - 3000):i + 6000] if i >= 0 else h[:5000])
run(yahoo)


# ---- 4. MoneyDJ ----
def moneydj():
    for nm, u in [("mdj_0007_00981A.html", "https://www.moneydj.com/ETF/X/Basic/Basic0007.xdjhtm?etfid=00981A.TW"),
                  ("mdj_0007b_00981A.html", "https://www.moneydj.com/ETF/X/Basic/Basic0007B.xdjhtm?etfid=00981A.TW"),
                  ("mdj_0007b_0050.html", "https://www.moneydj.com/ETF/X/Basic/Basic0007B.xdjhtm?etfid=0050.TW"),
                  ("mdj_0005_00981A.html", "https://www.moneydj.com/ETF/X/Basic/Basic0005.xdjhtm?etfid=00981A.TW")]:
        b = save(nm, u)
        if b:
            h = text(b); i = h.find("資料日期")
            open(os.path.join(OUT, nm + ".snip.txt"), "w", encoding="utf-8").write(re.sub(r"\s+", " ", h[max(0, i - 500):i + 5000]))
run(moneydj)


# ---- 5. 口袋證券 / CMoney 類彙整 ----
def pocket():
    b = save("pocket_00981A.html", "https://www.pocket.tw/etf/tw/00981A/fundholding/")
    if b: grep_endpoints("pocket", text(b), "https://www.pocket.tw/")
run(pocket)


# ---- 6. 投信官網（主動式） ----
def issuers():
    pages = {
        "ezmoney_00981A": "https://www.ezmoney.com.tw/ETF/Fund/Info?fundCode=49YTW",
        "nomura_00980A": "https://www.nomurafunds.com.tw/ETFWEB/product-description?fundNo=00980A&tab=Shareholding",
        "capital_00982A": "https://www.capitalfund.com.tw/etf/product/detail/399/portfolio",
        "fhtrust_00991A": "https://www.fhtrust.com.tw/ETF/etf_detail/ETF23",
        "cathay_00400A": "https://www.cathaysite.com.tw/ETF/detail/EDA",
        "yuanta_00990A": "https://www.yuantaetfs.com/product/detail/00990A/ratio",
        "allianz_00984A": "https://etf.allianzgi.com.tw/etf-info/E0001?tab=4",
        "taishin_00987A": "https://www.tsit.com.tw/ETF/Home/ETFSeriesDetail/00987A",
        "fsit_00994A": "https://www.fsitc.com.tw/FundDetail.aspx?ID=182",
    }
    for nm, u in pages.items():
        b = save(nm + ".html", u)
        if b: grep_endpoints(nm, text(b), u)
    # 已知可能的 API
    save("nomura_api_assets.json", "https://www.nomurafunds.com.tw/API/ETFAPI/api/Fund/GetFundAssets",
         data=json.dumps({"FundID": "00980A", "SearchDate": ""}), headers={"Content-Type": "application/json"})
    save("capital_api_buyback.json", "https://www.capitalfund.com.tw/CFWeb/api/etf/buyback",
         data=json.dumps({"fundId": "399", "date": None}), headers={"Content-Type": "application/json"})
    save("ezmoney_asset_excel.bin", "https://www.ezmoney.com.tw/ETF/Fund/AssetExcelNPOI?fundCode=49YTW")
run(issuers)


# ---- 7. 投信投顧公會 ETF 規模 ----
def sitca():
    b = save("sitca_in2629.html", "https://www.sitca.org.tw/ROC/Industry/IN2629.aspx?pid=IN22601_04")
run(sitca)

open(os.path.join(OUT, "_summary.txt"), "w", encoding="utf-8").write("\n".join(summary))
print("\n".join(summary))
