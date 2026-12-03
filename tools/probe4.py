"""第四輪：可疑殖利率（Yahoo 配息 vs MoneyDJ 配息記錄）"""
import os, re, sys, json, datetime
src = open(os.path.join(os.path.dirname(__file__), "probe.py"), encoding="utf-8").read()
g = {"__name__": "lib"}
sys.argv = [sys.argv[0], sys.argv[1] if len(sys.argv) > 1 else "probe-out"]
exec(src.split("# ---- 1.")[0], g)
save, text, fetch, summary, OUT, run = g["save"], g["text"], g["fetch"], g["summary"], g["OUT"], g["run"]

def chk():
    for c in ["00917", "00892", "00901", "00927", "00770", "0056", "00981A"]:
        try:
            r = json.loads(fetch(f"https://query1.finance.yahoo.com/v8/finance/chart/{c}.TW?range=2y&interval=1d&events=div%7Csplit")[2])["chart"]["result"][0]
            dv = r.get("events", {}).get("dividends", {}); sp = r.get("events", {}).get("splits", {})
            ds = sorted((datetime.datetime.utcfromtimestamp(v["date"] + 28800).strftime("%Y-%m-%d"), v["amount"]) for v in dv.values())
            cl = r["indicators"]["quote"][0]["close"]
            summary.append(f"YAHOO {c}: last close={cl[-1]} divs={ds[-8:]} splits={list(sp.values())}")
        except Exception as e:
            summary.append(f"YAHOO {c} FAIL {e}")
        try:
            h = text(fetch(f"https://www.moneydj.com/ETF/X/Basic/Basic0005.xdjhtm?etfid={c}.TW")[2])
            t = re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " | ", h))
            i = t.find("除息日")
            summary.append(f"MDJ0005 {c}: " + t[i:i + 1500])
        except Exception as e:
            summary.append(f"MDJ0005 {c} FAIL {e}")
run(chk)
open(os.path.join(OUT, "_summary.txt"), "w", encoding="utf-8").write("\n".join(summary))
print("\n".join(summary))
