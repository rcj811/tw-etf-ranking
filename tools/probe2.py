"""第二輪探測：e添富 ajax 參數、MoneyDJ 多檔持股日期、櫃買 ETF"""
import os, re, sys, json
sys.path.insert(0, os.path.dirname(__file__))
import importlib.util
spec = importlib.util.spec_from_file_location("p1", os.path.join(os.path.dirname(__file__), "probe.py"))
# 只借用 fetch/save 函式，不執行第一輪：以環境變數阻擋
os.environ["PROBE_LIB"] = "1"
src = open(os.path.join(os.path.dirname(__file__), "probe.py"), encoding="utf-8").read()
lib = src.split("# ---- 1.")[0]
g = {"__name__": "lib"}
sys.argv = [sys.argv[0], sys.argv[1] if len(sys.argv) > 1 else "probe-out"]
exec(lib, g)
save, text, fetch, summary, OUT, run = g["save"], g["text"], g["fetch"], g["summary"], g["OUT"], g["run"]

T = "https://www.twse.com.tw"


def js():
    for n in ["products-filter.js", "etf-product.js", "main.js", "filter.js"]:
        save("js_" + n, f"{T}/rsrc/sites/etfortune/js/{n}")
run(js)


def twse_ajax():
    hdr = {"X-Requested-With": "XMLHttpRequest", "Referer": T + "/zh/ETFortune/products"}
    save("ajaxProducts_post_empty.txt", T + "/zh/ETFortune/ajaxProductsResult", data={}, headers=hdr)
    save("ajaxProducts_get.txt", T + "/zh/ETFortune/ajaxProductsResult", headers=hdr)
    save("ajaxProducts_post_sort.txt", T + "/zh/ETFortune/ajaxProductsResult", data={"sort": "", "orderBy": "", "id": ""}, headers=hdr)
    save("etfExcel_get.bin", T + "/zh/ETFortune/etfExcel", headers=hdr)
    save("etfExcel_post.bin", T + "/zh/ETFortune/etfExcel", data={}, headers=hdr)
    for q in ["stkNo=00981A", "id=00981A", "stockNo=00981A&type=1"]:
        save(f"ajaxPerformance_{q.split('=')[0]}.txt", T + "/zh/ETFortune/ajaxPerformance?" + q, headers=hdr)
        save(f"ajaxPerformance_post_{q.split('=')[0]}.txt", T + "/zh/ETFortune/ajaxPerformance", data=q, headers=hdr)
    save("ajaxEtfInfoChart_get.txt", T + "/zh/ETFortune/ajaxEtfInfoChart?stkNo=00981A", headers=hdr)
    save("etfrank_openapi.json", "https://openapi.twse.com.tw/v1/ETFReport/ETFRank")
    save("sample_perf.json", T + "/sample/performanceChart.json")
run(twse_ajax)


def mdj():
    for c in ["00980A.TW", "00982A.TW", "00991A.TW", "00400A.TW", "00988A.TW", "00984A.TW", "00679B.TWO", "00878.TW", "00632R.TW", "00635U.TW", "006208.TW"]:
        b = save(f"mdj7b_{c}.html", f"https://www.moneydj.com/ETF/X/Basic/Basic0007B.xdjhtm?etfid={c}")
        if b:
            h = text(b)
            d = re.search(r"資料日期[：:]\s*([\d/]+)", h)
            rows = re.findall(r"<tr class=\"(?:even|odd)\">(.*?)</tr>", h, re.S)
            first = re.sub(r"<[^>]+>", " | ", rows[0]) if rows else ""
            first = re.sub(r"\s+", " ", first)[:150]
            summary.append(f"   MDJ {c}: date={d.group(1) if d else None} rows={len(rows)} first={first}")
    b = save("mdj_0005_00919.html", "https://www.moneydj.com/ETF/X/Basic/Basic0005.xdjhtm?etfid=00919.TW")
    if b:
        h = text(b); i = h.find("除息日")
        open(os.path.join(OUT, "mdj_0005_snip.txt"), "w", encoding="utf-8").write(re.sub(r"\s+", " ", h[max(0, i - 300):i + 3000]))
    # MoneyDJ 規模/基本資料
    b = save("mdj_0004_00981A.html", "https://www.moneydj.com/ETF/X/Basic/Basic0004.xdjhtm?etfid=00981A.TW")
    if b:
        h = text(b); i = h.find("規模")
        open(os.path.join(OUT, "mdj_0004_snip.txt"), "w", encoding="utf-8").write(re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " ", h[max(0, i - 2000):i + 3000])))
run(mdj)


def tpex():
    for nm, u in [("tpex_etf_list", "https://www.tpex.org.tw/openapi/v1/tpex_etf_list"),
                  ("tpex_mainboard_quotes", "https://www.tpex.org.tw/openapi/v1/tpex_mainboard_daily_close_quotes"),
                  ("tpex_etf_api_www", "https://www.tpex.org.tw/www/zh-tw/etf/etfList"),
                  ]:
        save(nm + ".txt", u, limit=20000)
run(tpex)


def yahoo_list():
    # Yahoo 台股 ETF 列表（上櫃債券 ETF 也在）
    save("yahoo_tw_etf_list.html", "https://tw.stock.yahoo.com/tw-etf", limit=400000)
run(yahoo_list)

open(os.path.join(OUT, "_summary.txt"), "w", encoding="utf-8").write("\n".join(summary))
print("\n".join(summary))
