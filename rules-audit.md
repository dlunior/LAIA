# LAIA path rules: what's hand-written and what's real data (audit, 6 Dec 2026, code at 0.1.359)

Every rule in the traffic engine that builds, changes or refuses an aircraft's path: arrivals, approaches, vectors, spacing manoeuvres and departures. For each: what it does, its fixed numbers, and whether it looks at the real ADS-B tracks.

- **Real data**: the rule's numbers come from the airport's own real tracks.
- **Partly**: real numbers, but squeezed by fixed limits, or used only in some cases.
- **No**: a fixed rule; the real tracks are never consulted.

The only check against real tracks is the "judge" (TrackShape). It flags a path that strays more than 3 nm from every real track (needs 30+ real tracks), or turns more than real traffic's 98th percentile + 45°. It is a fixed-width tube, not a cone, and it only gets a say in a few places (rule A9, and the logged "UNREALISTIC" checks after landing).

---

## A. Arrivals: from the STAR to the final

| # | Rule | What it does | Fixed numbers | Real data? |
|---|------|--------------|---------------|------------|
| A1 | STAR cut 8 nm from the airport | Any STAR point within 8 nm of the field is dropped; vectors take over from there | 8 nm | **No** |
| A2 | Chart "expect vectors after X" | STAR flown to that fix, then LAIA's vectors | none | No (chart text), used only when real tracks are off |
| A3 | Join the STAR from the hand-over | Direct to the first STAR fix that is ahead (not behind, not a >90° turn back) | 5 nm, 2 nm, 90° | No (geometry only; reasonable) |
| A4 | Real turn-off point on a STAR (StarTurnOff) | Where real arrivals leave the STAR: STAR flown to the last fix they still pass, then LAIA's vectors | ≥8 real tracks; "passes" = median within 2 nm; next fixes 2 / 1.5 nm off | **Real data** (the point), LAIA's own shape after it |
| A5 | STAR running past the field | STAR legs beyond the airport (going the landing way) are cut | 1 nm off centreline; base distance | No |
| A6 | Learned route model | GPU model predicts the way in from 45 nm | lined up = inside 12 nm, 0.3 nm, 20° | **Real data** (when the model is loaded and the route check doesn't refuse it) |
| A7 | Real-track fan / direction track | Copied real tracks off the STAR | 2 nm, 5 nm, 300°, 35–135% length, ≥3 tracks | Off: real tracks are no longer copied (your 28 Nov decision) |
| A8 | Approach joined where the STAR shares a fix | STAR → approach transition from that fix | none | No (published; fine) |
| A9 | Judge: published vs vectors | If the published way-in gets more faults from the judge than LAIA's vectors, vectors are used | judge = 3 nm tube | **Partly**: the only rule that asks the real tracks first; fixed-width tube |
| A10 | ILS/LOC the STAR doesn't lead into | Vectors (downwind/base/intercept) to the localizer, then the approach's fixes inside the join | 0.5 nm, 0.3 nm | Partly (shape from B1) |
| A11 | Other approach the STAR doesn't lead into | Nearest published transition within 12 nm, else vectors to the approach's first fix, lined up at least 8 nm out (3 nm before the fix); keep 4 nm clear of the airport | 12 nm, 5 nm gap, 8 nm, 3 nm, 4 nm, 6 nm, 25° | **No** |
| A12 | **"Orlando rule" (ShapeFinal)** | A published join more than 35° off the final, or more than 11.5 nm out at more than 15°, is thrown away and replaced by downwind/base/intercept. Runs after A9, so it overrules the judge | 6 nm, 11.5 nm, 15°, 35°, 11 nm, 7 nm, 1 nm | **No** (this is the KSLC 34R problem) |
| A13 | Route refused (RouteProblem) | Way in refused if it crosses itself, turns more than 540°, leaves the final by more than 1 nm, or is longer than 2× straight + 40 nm; falls back to the standard way in | 540°, 1 nm, 0.3 nm, 20°, 25 nm, 2× + 40 nm | **No** (safety net; reasonable, but fixed) |
| A14 | Real-traffic altitude ceilings | Every 3 nm, no higher than real arrivals there (median + 500 ft); published floors win | 3 nm, +500 ft, ≥5 tracks, 1,500 ft, 2 nm, 300 ft/nm | **Real data** (altitudes) |

## B. The vectors shape (downwind, base, intercept)

| # | Rule | What it does | Fixed numbers | Real data? |
|---|------|--------------|---------------|------------|
| B1 | Shape per runway (ShapeFor) | Join distance, base turn, downwind distance, intercept angle from the runway's real arrivals (its flow from that direction first) | Join clamped 6–16 nm (25 with a flow), base join+1.5 to join+10, downwind 2–10 nm, intercept 15–45°; ≥5 tracks (≥8 per flow) | **Partly**: real numbers, but clamped, and taken from *all* arrivals even when almost none were vectored (34R: 17 of 382; 35: "joined 4 nm" is really the 5° offset approach course) |
| B2 | Default shape (no data) | Join 9.5 nm, base 12.5 nm, intercept 28° | as listed | No (fallback) |
| B3 | Straight-in cone (Vectors) | From behind the join point and within 30°: straight to the join | 30°, 2 nm | **No** |
| B4 | Go round the field, never over it | From beyond the airport near the centreline: out to the downwind first | 3 nm, 5 nm, 12 nm, 2 nm, 6 nm | No |
| B5 | Base from the side | Beyond the base turn and off to the side: base from about where it is, at least 16 nm out | 16 nm, 8 nm | No |
| B6 | Room for two turns on the base | Base leg at least long enough for 2 turns at 200 kt | 1.45 nm turn radius, 0.8–4 nm end of base | No (physics; fine) |

## C. Approaches

| # | Rule | What it does | Fixed numbers | Real data? |
|---|------|--------------|---------------|------------|
| C1 | **"Flyable" approach** | Rejects an approach whose last point is under 1.2 nm from the runway or more than 25° off the centreline | 1.2 nm, 25° | **No** (rejected KSLC RNAV 35) |
| C2 | Approach choice | The ATIS's approach; else an ILS first, then the RNAV with the most transitions | order ILS, RNAV, GPS, LOC | No (ATIS is real; the fallback order is fixed) |
| C3 | Neighbour's final | Avoids an approach running through a neighbouring airport's final | 1 nm within 2 nm | No |

## D. Spacing manoeuvres (they change the path)

| # | Rule | What it does | Fixed numbers | Real data? |
|---|------|--------------|---------------|------------|
| D1 | Trombone | Base turn moved out/in to fix a gap | step 4 nm; max = real base 90th percentile + 2 (12–30 nm), else 25 nm; 80° turn cap; 1.5 nm / 1 nm limits | **Partly** (the outer limit) |
| D2 | Delay vectors | Dogleg off the route and back | ≥8 nm of route; rejoin by 25 nm and ≥9.5 nm out; 30/45/60° tiers; 70° | **No** |
| D3 | Break-off / circuit | Out of the sequence and round again | 22° bank, 200 kt | No |
| D4 | Turns drawn at 22–25° of bank | All corners sized at 25° (vectors 22°) at the planned speed | 25°, 22°, 280/250/210/180/160 kt by distance | No (physics; fine) |

## E. Departures

| # | Rule | What it does | Fixed numbers | Real data? |
|---|------|--------------|---------------|------------|
| E1 | SID flown as published, hybrid "heading then direct" | Heading legs flown 2–6 nm, then direct to the next fix still ahead | 0.4 × distance, 2–6 nm, 90° | No |
| E2 | SID ends in "expect vectors" | Made-up 5 nm heading dropped; learned vectors take over | 5 nm | Real data if learned |
| E3 | Learned departure path | The typical real path off the runway towards the destination; dropped if it turns more than 200° | 200° in 25 nm | **Real data** (the median real path, for radar-vector SIDs) |
| E4 | Learned departure vectors | Runway heading to where real ones turn, the real heading, on course where real ones go on course | 2 nm minimum, ±90°, 25 nm | **Real data** (numbers) |
| E5 | No data | 4 nm straight, then toward the destination (max 120° off) or a random 30–90° turn | 4 nm, 120°, 30–90° | No (fallback) |
| E6 | Turn-backs over 110° | Flown as a pilot flies them: turn toward the next point, then direct | 110°, 15° steps | No (physics; fine) |
| E7 | Corner speeds | 190 kt first 3 nm, 230 to 8 nm, 250 below 10,000, 290 above; 800 ft/nm climb | as listed | No |
| E8 | Climb released early | "Climb above 6,000 (under the arrivals' lowest at-or-above)" / SID top altitude | chart / STAR data | No (from charts) |
| E9 | Hand-off to the whole sky | At 14,000 ft | 14,000 ft | No |

---

## What this shows

1. **Real data is used in pieces, not as the judge.** A4, A6, A14, B1, D1, E2–E4 take numbers from real tracks. But nothing checks the *finished* path against where real aircraft fly before it's used, except A9, and A9 runs before A12 and is overruled by it.
2. **Fixed rules that can overrule real traffic:** A1 (8 nm STAR cut), A11, **A12 (Orlando rule)**, A13, B3, B4, B5, **C1 (1.2 nm minimum final)**, D2. Each was added for one airport's problem.
3. **B1 mixes two different things.** Its numbers come from every real arrival, vectored or not. Where real traffic flies the published approach (KSLC 34R, 35), "where they join the final" describes the approach, not vectors, and LAIA then draws vectors to a misleading join point.
4. **The judge is a 3 nm tube**, the same width 30 nm out as 3 nm out. Real traffic spreads out with distance, so a fair check needs a cone: the real tracks' spread at each distance.

## The proposed order (your rule)

1. Build every candidate way in: the published procedure, LAIA's vectors, the learned model's way.
2. Keep the ones inside the runway's real-track cone; prefer the published procedure when it's inside.
3. Only when none are inside: the fixed rules above may propose fixes, and a fix is used only if it ends up inside the cone (or closer to it).
4. Fixed rules decide alone only where there are no real tracks (an airport the Collector doesn't cover).
