"""LAIA Step 7, stage 2: one model per controller technique, learned across all the hubs from the moments the miner
found in the real tracks (user, 28 Nov: "it should be learning techniques, not field by field quirks").

Input: tech_rows.bin from LAIA Server (rows of 21 floats: kind, label, held back, the situation (16), two extras).
The situation never says which airport it is: how far out (nm), height over the field (ft), ground speed (kt),
vertical speed (ft/min), along and off its runway's centreline (nm), sin/cos of its track against the runway's,
traffic within 5 nm and 3,000 ft below and above (count), how close the nearest below/above is (ft), traffic crossing
within 8 nm and 2,000 ft (count), the nearest going its way ahead (nm), arrivals within 30 nm, arrival (1) or not.

For each technique — a descent stopped, a climb stopped, speed taken off, a vector (a turn away from any published fix):
- "when": the chance a controller does it now, from the situation (a small network; rows when it was done against
  every minute when nothing was done);
- "how much": for speed, the knots taken off; for a vector, the degrees turned (sign: towards the runway's side or
  away is in the situation); for a stopped descent or climb, how long it's held (s).
Held-back days (every seventh day) are never trained on; each model's score on them is printed against a plain guess
(how often it happens at all, and the average amount), so it's plain whether it learned anything.
Output: techniques.json for LAIA Server (it runs the networks itself).

Usage: python train_techniques.py --data <dir with tech_rows.bin> --out <techniques.json> [--pylib <dir>] [--cpu] [--epochs N]
"""
import argparse
import json
import os
import sys
import time

COLS = 21
NSIT = 16
KINDS = {1: "descent_stop", 2: "climb_stop", 3: "speed_cut", 4: "vector"}
NAMES = {1: "stopping a descent", 2: "stopping a climb", 3: "taking speed off", 4: "a vector"}
# Scales so every input is about 0..1 (the C# side divides by the same).
SCALE = [60, 18000, 400, 4000, 40, 10, 1, 1, 10, 10, 3000, 3000, 10, 15, 30, 1]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--pylib", default="")
    ap.add_argument("--epochs", type=int, default=12)
    ap.add_argument("--cpu", action="store_true")
    a = ap.parse_args()
    if a.pylib and a.pylib not in sys.path:
        sys.path.insert(0, a.pylib)
    import numpy as np
    import torch
    import torch.nn as nn
    # The same data gives the same model (2 Dec: a fresh random start each run made the tests that use it flicker).
    import random
    random.seed(7); np.random.seed(7); torch.manual_seed(7)

    raw = np.fromfile(os.path.join(a.data, "tech_rows.bin"), dtype="<f4")
    if raw.size % COLS:
        raise SystemExit(f"tech_rows.bin has {raw.size} numbers, not rows of {COLS}")
    rows = raw.reshape(-1, COLS)
    dev = torch.device("cuda" if torch.cuda.is_available() and not a.cpu else "cpu")
    where = torch.cuda.get_device_name(0) if dev.type == "cuda" else "the processor"
    print(f"learning techniques from {len(rows):,} moments on {where}", flush=True)
    t0 = time.time()
    scale = np.array(SCALE, dtype=np.float32)

    def prep(x):
        x = x.copy()
        x[x <= -9000] = 0
        x[:, 10] = np.minimum(x[:, 10], 3000)
        x[:, 11] = np.minimum(x[:, 11], 3000)
        x[:, 13] = np.minimum(x[:, 13], 15)
        return x / scale

    class Net(nn.Module):
        def __init__(s, nin=NSIT, h=64):
            super().__init__()
            s.l1 = nn.Linear(nin, h); s.l2 = nn.Linear(h, h); s.out = nn.Linear(h, 1)

        def forward(s, x):
            return s.out(torch.relu(s.l2(torch.relu(s.l1(x)))))

        def export(s):
            def m(t):
                return [[round(float(v), 6) for v in r] for r in t.detach().cpu().numpy()]

            def b(t):
                return [round(float(v), 6) for v in t.detach().cpu().numpy()]
            return {"emb": [], "layers": [
                {"w": m(s.l1.weight), "b": b(s.l1.bias), "relu": True},
                {"w": m(s.l2.weight), "b": b(s.l2.bias), "relu": True},
                {"w": m(s.out.weight), "b": b(s.out.bias), "relu": False}]}

    def train(x, y, held, loss_kind):
        net = Net().to(dev)
        X = torch.tensor(x, device=dev); Y = torch.tensor(y, dtype=torch.float32, device=dev).unsqueeze(1)
        tr = torch.nonzero(torch.tensor(~held, device=dev)).squeeze(1)
        opt = torch.optim.Adam(net.parameters(), lr=2e-3)
        bs = int(min(16384, max(256, len(tr) // 100)))   # at least ~100 steps an epoch, however few the rows
        for ep in range(a.epochs):
            idx = tr[torch.randperm(len(tr), device=dev)]
            for k in range(0, len(idx), bs):
                bi = idx[k:k + bs]
                p = net(X[bi])
                loss = nn.functional.binary_cross_entropy_with_logits(p, Y[bi]) if loss_kind == "when" else nn.functional.smooth_l1_loss(p, Y[bi])
                opt.zero_grad(); loss.backward(); opt.step()
        return net, X, Y

    def auc(score, label):
        o = np.argsort(score)
        r = np.empty(len(score)); r[o] = np.arange(1, len(score) + 1)
        pos = label > 0.5; npos = pos.sum(); nneg = len(label) - npos
        if npos == 0 or nneg == 0:
            return float("nan")
        return float((r[pos].sum() - npos * (npos + 1) / 2) / (npos * nneg))

    out = {"id": "tech-" + time.strftime("%Y%m%d-%H%M", time.gmtime()), "trained": time.strftime("%Y-%m-%d %H:%M UTC", time.gmtime()),
           "scale": SCALE, "models": {}}
    for k, name in KINDS.items():
        r = rows[rows[:, 0] == k]
        if len(r) < 200 or r[:, 1].sum() < 50:
            print(f"{NAMES[k]}: only {int(r[:, 1].sum())} seen — not learned", flush=True)
            continue
        x = prep(r[:, 3:3 + NSIT]); y = r[:, 1]; held = r[:, 2] > 0.5
        net, X, Y = train(x, y, held, "when")
        entry = {"when": net.export(), "rate": float(y[~held].mean())}
        with torch.no_grad():
            s = net(X[torch.tensor(held, device=dev)]).squeeze(1).cpu().numpy() if held.any() else np.array([])
        a_when = auc(s, y[held]) if held.any() else float("nan")
        entry["auc"] = None if a_when != a_when else a_when
        # How much, from the moments it was done.
        ev = r[r[:, 1] > 0.5]
        amt_col = 19   # x1
        amount = np.abs(ev[:, amt_col]) if k == 4 else ev[:, amt_col]
        sc = 60.0 if k == 4 else 40.0 if k == 3 else 300.0
        xa = prep(ev[:, 3:3 + NSIT]); ya = amount / sc; ha = ev[:, 2] > 0.5
        net2, X2, _ = train(xa, ya, ha, "how")
        with torch.no_grad():
            pa = net2(X2[torch.tensor(ha, device=dev)]).squeeze(1).cpu().numpy() * sc if ha.any() else np.array([])
        mae = float(np.abs(pa - amount[ha]).mean()) if ha.any() else float("nan")
        base = float(np.abs(amount[ha] - amount[~ha].mean()).mean()) if ha.any() else float("nan")
        entry["how"] = net2.export(); entry["how_scale"] = sc
        unit = "°" if k == 4 else " kt" if k == 3 else " s held"
        out["models"][name] = entry
        print(f"{NAMES[k]}: {int(y.sum()):,} times seen; on held-back days, shown a moment a controller did it and one when "
              f"nothing was done, the model picks the right one {(100 * a_when if a_when == a_when else 0):.0f}% of the time (a coin: 50%); how much: "
              f"within {mae:.0f}{unit} (the average alone: within {base:.0f}{unit})", flush=True)
    tmp = a.out + ".tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump(out, fh, allow_nan=False)
    os.replace(tmp, a.out)
    print(f"written {out['id']} in {time.time() - t0:.0f} s", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
