# AcrDamageProbe — collision damage test (2026-12-05)

UE4SS Lua probe. Top right of the screen, always on, no keys:

- **Event** line: damage ON/OFF and the Collisions level of the race event (+ the event's multiplier for it).
- **Car** line: the car's `DamageCollisionsMultiplier`, wear and failure multipliers. Expected 0 / 0.5 / 1.0 / 1.2 for
  Off / Light / Severe / Realistic.
- **Hits** count, slow wear total, map name.
- Damaged parts with life (out of 100) and state, then the last 6 hits (part, life lost, seconds ago).

Log: `ue4ss/Mods/AcrDamageProbe/damage-log.csv`, one line per part per hit, with the camera position.

## Test plan

Set the event to **damage ON, Collisions Realistic** (Severe works too; Light halves the numbers). Same car on every stage
(any stock car).

| # | Stage | Do | Expected from the code |
|---|---|---|---|
| 1 | Menu → stage loaded | Read the Event and Car lines before driving | Car multiplier = the level's value (1.2 Realistic); if it stays 1.0 the copy is elsewhere |
| 2 | Stock (Munster or Hafren South) | Hit a wall / pole / guardrail at 60–100 km/h, front first | Hits on engine, radiator, intercooler, front suspensions / wheel geometry |
| 3 | Stock | Hit a tree trunk | Hits (trees are baked capsules) |
| 4 | Stock | Land hard / roll onto the roof on open ground, no wall | Hits from the ground (inferred, untested) |
| 5 | Tossa Sant Feliu | Same wall / guardrail / rock hit as 2 | **No hits** (owners don't resolve), the car still stops |
| 6 | Tossa | Drive slowly into a tree | Probably no collision at all (no tree colliders baked) |
| 7 | Tossa | Hard landing / roll on open ground | No hits |
| 8 | Any | Same hit with Collisions Light | About 0.42× the Realistic loss (0.5 / 1.2) |

Note the time of each test (the log has wall-clock time) or say "now" so the lines can be matched.
