"""CI check for train_techniques.py: synthetic moments where controllers stop a descent when traffic is crossing
within 8 nm and take speed off by the gap to the one ahead; the models must learn both (held-back score well above a
coin) and be written where the C# tests read them (LAIA_TEST_TECH)."""
import argparse, json, os, random, struct, subprocess, sys, tempfile


def main():
    ap = argparse.ArgumentParser(); ap.add_argument("--out", required=True); a = ap.parse_args()
    rnd = random.Random(3)
    d = tempfile.mkdtemp(prefix="laia-tech-")
    rows = []
    for i in range(30000):
        held = 1.0 if i % 7 == 0 else 0.0
        dist = rnd.uniform(5, 45); agl = dist * 300 + rnd.uniform(-1000, 1000); cross = rnd.choice([0, 0, 0, 1, 2]); ahead = rnd.uniform(2, 15)
        sit = [dist, agl, 250, -1500, -dist, rnd.uniform(0, 5), 0, 1, 0, 0, 3000, 3000, cross, ahead, 8, 1]
        # stopped descent: likely with crossing traffic
        p = 0.6 if cross > 0 else 0.05
        lab = 1.0 if rnd.random() < p else 0.0
        rows.append([1, lab, held] + sit + [90 if lab else 0, agl])
        # speed cut: likely when close behind; amount bigger the closer
        p2 = 0.7 if ahead < 5 else 0.05
        lab2 = 1.0 if rnd.random() < p2 else 0.0
        rows.append([3, lab2, held] + sit + [(40 - 4 * ahead) if lab2 else 0, 230])
    with open(os.path.join(d, "tech_rows.bin"), "wb") as fh:
        for r in rows:
            fh.write(struct.pack("<21f", *r))
    here = os.path.dirname(os.path.abspath(__file__))
    out = subprocess.run([sys.executable, os.path.join(here, "train_techniques.py"), "--data", d, "--out", a.out, "--cpu", "--epochs", "8"], capture_output=True, text=True)
    print(out.stdout, out.stderr)
    if out.returncode:
        return out.returncode
    m = json.load(open(a.out))
    for name in ("descent_stop", "speed_cut"):
        assert name in m["models"], name
        assert m["models"][name]["auc"] > 0.75, (name, m["models"][name]["auc"])
    print("technique models trained and written:", a.out)
    return 0


if __name__ == "__main__":
    sys.exit(main())
