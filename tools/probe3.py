"""第三輪：櫃買 ETF 清單與規模、MoneyDJ 基本資料、Yahoo 配息完整性"""
import os, re, sys, json
src = open(os.path.join(os.path.dirname(__file__), "probe.py"), encoding="utf-8").read()
g = {"__name__": "lib"}
sys.argv = [sys.argv[0], sys.argv[1] if len(sys.argv) > 1 else "probe-out"]
exec(src.split("# ---- 1.")[0], g)
save, text, fetch, summary, OUT, run = g["save"], g["text"], g["fetch"], g["summary"], g["OUT"], g["run"]


def clean(h): return re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " ", h))


def tpex():
    b = save("tpex_quotes.json", "https://www.tpex.org.tw/openapi/v1/tpex_mainboard_daily_close_quotes")
    if b:
        d = json.loads(b)
        summary.append("   tpex keys: " + ",".join(d[0].keys()))
        etf = [x for x in d if re.match(r"^0\d{3,5}[A-Z]?$", x.get("SecuritiesCompanyCode", ""))]
        summary.append(f"   tpex etf-like: {len(etf)} e.g. " + "; ".join(f"{x['SecuritiesCompanyCode']} {x.get('CompanyName')} {x.get('Close')}" for x in etf[:12]))
        os.remove(os.path.join(OUT, "tpex_quotes.json"))
    # 櫃買新網站 ETF 頁面使用的 API
    for nm, u in [("tpex_etf_info", "https://www.tpex.org.tw/zh-tw/product/etf/product/info.html"),
                  ("tpex_etf_dividend", "https://www.tpex.org.tw/zh-tw/product/etf/dividend/info.html")]:
        b = save(nm + ".html", u)
        if b:
            h = text(b)
            js = re.findall(r'<script[^>]+src="([^"]+)"', h)
            summary.append(f"   {nm} scripts: {js}")
            for s in js:
                if "jquery" in s or "gtag" in s: continue
                u2 = s if s.startswith("http") else "https://www.tpex.org.tw" + (s if s.startswith("/") else "/zh-tw/product/etf/product/" + s)
                try:
                    t = text(fetch(u2)[2])
                    eps = sorted(set(re.findall(r"""['"`](/(?:www|openapi|api)[^'"`\s]{3,120})['"`]""", t)))
                    summary.append(f"   {u2}: {len(t)} chars; eps: {[e for e in eps if 'etf' in e.lower()][:40]}")
                except Exception as e:
                    summary.append(f"   {u2} FAIL {e}")
    for nm, u, data in [("tpex_www_etf_list_post", "https://www.tpex.org.tw/www/zh-tw/etf/list", {"response": "json"}),
                        ("tpex_www_etf_info_post", "https://www.tpex.org.tw/www/zh-tw/etf/info", {"response": "json"}),
                        ("tpex_www_etf_dividend", "https://www.tpex.org.tw/www/zh-tw/etf/dividend", {"response": "json"})]:
        b = save(nm + ".txt", u, data=data, limit=4000)
run(tpex)


def mdj():
    for c in ["00679B.TW", "00937B.TW", "00679B.TWO"]:
        b = save(f"mdj7b_{c}.html", f"https://www.moneydj.com/ETF/X/Basic/Basic0007B.xdjhtm?etfid={c}")
        if b:
            h = text(b); d = re.search(r"資料日期[：:]\s*([\d/]+)", h)
            summary.append(f"   MDJ7B {c}: len={len(h)} date={d.group(1) if d else None} rows={len(re.findall(r'<tr class=.(?:even|odd).>', h))}")
    for c in ["00981A.TW", "00679B.TW", "0050.TW"]:
        b = save(f"mdj4_{c}.html", f"https://www.moneydj.com/ETF/X/Basic/Basic0004.xdjhtm?etfid={c}")
        if b:
            t = clean(text(b)); i = t.find("基本資料")
            j = t.find("成立日期")
            open(os.path.join(OUT, f"mdj4_{c}.txt"), "w", encoding="utf-8").write(t[max(0, j - 1500): j + 3000] if j > 0 else t[:4000])
    # 規模排行（台股 ETF 全部）
    b = save("mdj_home.html", "https://www.moneydj.com/ETF/X/default.xdjhtm")
    if b:
        links = sorted(set(re.findall(r'href="([^"]*(?:Rank|rank)[^"]*)"[^>]*>([^<]{1,20})<', text(b))))
        open(os.path.join(OUT, "mdj_rank_links.txt"), "w", encoding="utf-8").write("\n".join(f"{a}\t{b}" for a, b in links))
run(mdj)


def yahoo():
    for c in ["00981A.TW", "0056.TW", "00679B.TWO", "00937B.TWO"]:
        b = save(f"y_{c}.json", f"https://query1.finance.yahoo.com/v8/finance/chart/{c}?range=2y&interval=1d&events=div%7Csplit")
        if b:
            r = json.loads(b)["chart"]["result"][0]
            dv = r.get("events", {}).get("dividends", {})
            import datetime
            ds = sorted((datetime.datetime.utcfromtimestamp(v["date"] + 28800).strftime("%Y-%m-%d"), v["amount"]) for v in dv.values())
            summary.append(f"   yahoo {c}: n={len(r['timestamp'])} first={datetime.datetime.utcfromtimestamp(r['timestamp'][0]).date()} divs={ds[-6:]}")
            os.remove(os.path.join(OUT, f"y_{c}.json"))
run(yahoo)


def twse_div():
    # e添富配息資訊頁面（全部 ETF 的配息）是否有 ajax
    b = save("twse_divlist.html", "https://www.twse.com.tw/zh/ETFortune/dividendList", limit=0)
    if b:
        t = text(b)
        i = t.find("00981A")
        open(os.path.join(OUT, "twse_divlist_snip.txt"), "w", encoding="utf-8").write(t[max(0, i - 2500): i + 1500])
        eps = sorted(set(re.findall(r"""['"](/zh/ETFortune/[A-Za-z]+)['"]""", t)))
        summary.append(f"   divlist endpoints: {eps}")
run(twse_div)

open(os.path.join(OUT, "_summary.txt"), "w", encoding="utf-8").write("\n".join(summary))
print("\n".join(summary))
