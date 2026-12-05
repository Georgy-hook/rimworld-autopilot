# 0.0.10 — 5 December 2026

- The Windows setup assistant now obtains and installs both mods for RimWorld **1.7.5028 rev893**. Upgrading from 0.0.8 or 0.0.9 no longer requires finding ZIPs, extracting them or editing the ordinary mod configuration by hand.
- Review the proposed changes and confirm once. Setup uses the verified bundled RIMAPI where possible and downloads any needed archive from its pinned GitHub release. Harmony comes from its maintainers. It checks the mods before applying changes, keeps a backup and leaves already-correct mods in place. The source installer supports `-InstallMods` for explicit approval.
- The [setup and rollback guide](SETUP-RIMWORLD17.md) lists the supported DLC and load order. Neither the RIMAPI binaries nor the colony decision logic changed in this update. The 1.6 setup remains separate.

# 0.0.9 — 5 December 2026

### RimWorld 1.7 compatibility

- Added a separate, unofficial **RIMAPI 1.12.0.1** for Windows **RimWorld 1.7.5028 rev893**. It combines upstream RIMAPI v1.12.0 with the Autopilot routes. Both the ordinary mod and its corresponding source are release downloads. Harmony for RimWorld **3.0.4.0** is a separate download from its maintainers.
- For both fresh installs and upgrades from 0.0.8, [prepare the two mods and normal profile](SETUP-RIMWORLD17.md) before configuring the desktop app. The 1.7 setup path validates the files without overwriting them with the 1.6 mod. Launch checks reject an unverified build, unexpected active packages or an endpoint owned by a different process.
- Verified on an ordinary three-colonist map: the live route catalogue matched all 316 expected entries; ending and logistics reads worked; ticks advanced between two confirmed pauses. A speed request now reports an error when the game did not apply it. A separate installed-game check connected the panel at the main menu. These checks did not run an autonomous campaign or prove the execution of every route.
- The admitted 1.7 profile uses Harmony, Core, Royalty, Ideology, Biotech, Anomaly, then RIMAPI. Stock upstream RIMAPI, a second copy with the same package ID, other active mods or DLC combinations, and other 1.7 builds are not substitutes. Keep a backup and try a copy of your save first. The 1.6 code and installation path remain separate.

### Previously developed on the public 0.0.9 branch

- Preserve selected combat control through bounded native deferrals, exact job
  ownership and ordinary movement startup. A found path alone does not prove a
  new withdrawal has started. Completed arrival receipts cannot close a later
  withdrawal without new movement.
- Coordinate finite covering-fire transfers, physician access and separate
  firing positions. A covering gun's cooldown does not complete its movement
  commitment; optional range changes retain actual remaining fire support.
- Protect current and queued treatment, food/sleep recovery and safe return to
  care. Bound native path searches, release owned paths and retain explicit
  partial/error readback without repeating already accepted actions.
- Extend native projectile/friendly-fire checks and isolated raid regression
  coverage. Passed 1,663 Python tests and 61 native boundary suites. The latest
  rush/ranged focus pair cleared with all defenders alive and stabilized, but
  included downed defenders; sustained reliability and the complete eleven-case
  series remain unqualified. See the
  [combat candidate audit](docs/audits/combat-control-candidate-2026-10-26.md).

- Keep wood, metals and stone on ground rather than shelves, including loaded
  material derivatives. Separate hay, incubation, corpses, unfinished work,
  hazardous goods and special biological/anomaly items from ordinary shelves.
- Replace arbitrary shelf widening with reviewed profiles and a freshly
  validated restriction that preserves safe existing settings. Require an
  explicit profile for paid storage blueprints.
- Reviewed 449 installed XML item definitions; passed 75 native assertions and
  1414 Python tests. These changes are source changes, not a live campaign
  migration. See the [shelf policy audit](docs/audits/shelf-item-policy-2026-10-11.md).

# 0.0.8 — 11 October 2026

- Recover locally from oversized comparisons while preserving complete protected
  clinical facts and recording the budget failure. Keep the director ready.
- Repeat food, shared fuel, room climate and public weather duration through
  quest/reward choices; expose neutral pod patients to native rescue and tending.
- Preserve mood causes, Brawler and observed ideological weapon penalties;
  distinguish unavailable mining workers from an explicit model refusal.
- Expose manufacturing prerequisites and finite goals without claiming crafted
  products. Preserve funded materials and actual component demand.
- Add filtered storage roles, specialized shelves, facility-adjacent warehouse
  plans and floor alternatives. Reject bogs, unknown cells and ordinary storage
  under thick mountain roofs. Remove heaters/campfires from freezer templates.
- Add a conditional cooler-exhaust insect enclosure with native terrain, builder,
  material and power checks. Infestation placement and heat kills remain unproved.
- Passed 1414 Python tests, isolated native boundaries and 313 offline routes;
  real cached CUDA replay recovered the recorded budget failure. See the
  [decision and storage audit](docs/audits/storage-and-decision-recovery-2026-10-11.md)
  for measured results and limitations.

- Default model startup to Automatic, test real CUDA kernels, retry device
  failures once on CPU and expose actual model placement in GUI settings.
  AMD computers and machines without a discrete GPU use CPU mode in this
  Windows package; ROCm/DirectML acceleration is not provided.
- Corrected the unavailable `laya==0.3.7` dependency to the tested `0.3.4`
  package used by the cached runtime.

- Fixed zero-work markers becoming construction frames: blueprint placement now
  follows the loaded vanilla WorkToBuild rule, including caravan and DLC spots.
  Validated placement repairs matching legacy plans, retains completed-marker
  identity, exports instant/work metadata and finite progress, and rejects worker
  assignments to invalid instant projects. Ordinary paid construction remains
  subject to normal materials, skill and work. See the
  [API contract](docs/API_INSTANT_CONSTRUCTION.md) for verification limits.
- Added a common quest/letter review that preserves full public terms within
  actual Laya token limits, with colony and chosen ending on every page.
- Added grouped public rewards, exact reward/accepter selection and native
  offer-version/expiry/eligibility validation; letter and ending entry points
  cannot bypass the review. Pawn rewards are possible population, not promised labor.
- Shared pending interaction memory prevents immediate monolith reassignment
  through another worker/module; nested choices retain food and clinical facts.
- Audited all 120 installed quest scripts, passed 1223 Python tests and native
  checks/build. Actual cached Laya deferred the recorded deserter crisis and
  accepted a prepared trade fixture. No colony was launched with these changes.
- See the [quest audit](docs/audits/quest-prompts-native-contract-2026-10-07.md)
  for scope, reproduction and remaining live/monument limitations.
- Corrected the combined clinical/quest context overflow by deduplicating equal
  observations and compacting complete thermal facts without dropping dangers.

# 0.0.7 — Tagged base, 6 October 2026

This section records the source changes prepared for tag `v0.0.7`. Later
working corrections are listed above; no autonomous victory is claimed. See the
[current documentation index](docs/README.md) and
[API/loop audit](docs/audits/api-loop-audit-2026-10-02.md) for reviewed coverage.

## Final colony fixes — 6 October 2026

- Fixed production refusals returning every few seconds at 3×. Declined
  alternatives now retain a minimum real-time and game-time cooldown; a genuinely
  changed feasible opportunity remains available.
- Restricted outdoor kitchen cleanup to the food station's local footprint.
  Preparation-only choices explicitly say that they do not produce food.
- Added ordinary protection choices for allied Berserk. Native ownership binds
  an API-issued defensive attack to its exact job and mental-state session;
  stale owned attacks can be cancelled after downing or recovery. Allied pawns
  are excluded from finishing orders in both Python and the native executor.
- Recheck post-combat caregivers before issuing orders and observe the exact
  assigned job and patient afterward. Existing care is preserved; assignment
  acceptance remains separate from treatment completion.
- Preserve starvation, bleeding and acute recreation facts in short model
  comparisons even without a temperature emergency. Feasible recreation
  responses remain visible during a food crisis; waiting reports observed
  workers rather than claiming that survival work has already been ordered.
- Recorded definitive defeat of the 5–6 October colony and a dated observation
  history. About 3h56m of retained autonomous phases advanced its overall game
  history to 46.189 days; no autonomous victory was demonstrated.
- Offline release gates: 1174 Python tests passed, 308 API routes audited with
  no missing direct calls or duplicates, five native kitchen-boundary cases
  passed, and Release-1.6 compiled with zero warnings/errors. See
  [0.0.7 readiness](docs/RELEASE_READINESS_0.0.7.md) for remaining live and
  installation checks recorded at preparation time. Subsequent colonies and
  observed failures are documented in the playtest history.

## Earlier candidate changes

- Added registered production, sustenance, resilience, society, progression,
  specialist and affordance domains. Laya receives bounded benefit, risk, cost,
  inaction and uncertainty for choices; subsequent observations remain distinct
  from command acceptance.
- Added wildlife and inspiration modules. Hunting compares actual eligible
  hunters or selected groups, weapons, worn armor, health and native animal
  retaliation separately from a comparative injury-risk estimate. Scoped group
  ownership and observed jobs protect hunting from peaceful stand-down loops.
- Animal training now exposes every loaded trainable, prerequisites, learned
  steps, decay, handler readiness and master/follow policy. A requested training
  policy remains distinct from completed learning.
- Timed and single-use inspirations reach profession and exact-worker choices
  for taming, recruitment, production, surgery and trade. Native session identity
  prevents spending an expired or replaced inspiration on a stale choice.
- Fixed the observed downed-raider order selecting a nonviolent colonist and
  omitting the native finishing flag. Explicit finishing orders validate the
  actor, reobserve the actual job and stop retrying stalled actor/target pairs.
- Fixed observed preservation deferrals expiring between decisions at fast game
  speed. Stage/subject memory covers the declined alternatives, while meaningful
  new conditions permit reconsideration. Storage context separates actual food
  items from standing grazing plants; emergency food focus uses native hunt plans.
- Expanded live crop/season, blight, augmentation, equipment, trained-animal,
  medical, kitchen, storage and DLC context with ordinary game executors.
- Added campaign identity and cross-map goal persistence, staged connected ship
  construction, travel supply/manifest checks, royal hospitality prerequisites
  and explicit Core/DLC ending continuations. Odyssey runtime validation remains
  pending where its Data is unavailable.
- Corrected repeated or suppressed care/utility decisions, stale API selection
  handling, canceled caravan intent, empty native continuations and target/session
  freshness. Per-module audit reports distinguish Python fixtures, native source
  checks and actual gameplay evidence.
- Isolated domain preparation failures and extended retry backoff to world/modal
  reads. Updated source/installer version metadata and the documentation map.
- Added exact-plan expedition previews with native nutrition, both travel legs,
  carrying capacity and home reserves. Failed previews become dated planning
  evidence; formation acceptance is separate from travel or rescue completion.
- Reconcile partial rooms and hospitals against their saved layouts before
  repairing missing elements. Failed choices retain a real-time retry floor at
  3× game speed without hiding other patients, buildings or projects.
- Corrected the observed startup equipment loop by sharing candidate, parameter
  and execution plans. Added repeated-cycle fixtures, native active-job context,
  exact-target retry histories and nonmodal scheduler fallthrough. See the
  [2026-10-03 incident and verification](docs/audits/startup-loop-replay-2026-10-03.md);
  the subsequent colony outcome is recorded in the playtest journal.
- Following Requader's founder losses, added a verified temporary-bed, rescue and
  feeding chain, controllable caregiver checks, blood-loss urgency context and
  malnutrition emergency pacing. Optional weapon/drug deferrals now survive
  unrelated state drift; observed starter construction enables an eligible builder.
- Injured shooters retain verified stationary shots, traveling medical jobs are
  distinguished from bedside care, and retreat can seek a covering ally through
  a checked path. Native death events preserve the exact culprit where supplied.
  These repairs have offline verification; no new colony was launched. See the
  [Requader postmortem](docs/audits/requader-postmortem-2026-10-03.md).

# 0.0.6 — construction coverage, fire response and colony survival

The 0.0.6 release includes the construction and fire changes originally developed on the 0.0.7 feature branch. Live results and remaining limitations are recorded in `docs/RELEASE_READINESS_0.0.6.md` and `docs/CONSTRUCTION_FIRE_AUDIT_0.0.6.md`.

- The construction catalog now exposes all 533 player construction definitions seen in the tested RimWorld 1.6 game, including 301 constructed terrains. Laya can select unlocked definitions by category and exact ID; the bridge checks research, compatible materials and actual placement rules. A controlled audit received normal site responses for all 533 definitions.
- Butcher spots, butcher tables and simple research benches are available through the same catalog. In a 3× run Laya placed a SimpleResearchBench, and the colony completed it. Laya chose a research project, but research points did not advance in that observation; effective research staffing remains to be verified.
- Construction orders that cannot proceed because of reachability, materials or skill return an actionable non-applied result instead of an API error. The director also skips an already finished floor.
- A fire threatening buildings in the Home area remains an urgent choice after the incident event has passed. Laya can raise each eligible colonist's Firefighter priority to 1. In a replay beginning with 54 fires, colonists performed firefighting work and the blaze reached zero; substantial property loss remains possible. Post-combat context was shortened to avoid model input overflow during that scenario.

- Laya now identifies a pile of animal carcasses without a processing station, can choose a free Butcher spot beside the actual pile, and adds an active forever butchering bill in the same action. A controlled 3× replay showed Laya choosing it and two carcasses turning into 78 raw meat.
- A fresh-colony replay exposed a colonist sealed behind completed walls while food was nearby. Laya can choose to open the blocked path; the affected colonist then reached food and recovered.
- The director resolves stonecutting recipes from the completed workbench instead of assuming a nonexistent recipe ID.
- A vanished combat job target no longer puts the entire decision cycle into error backoff. Token-budget probes are bounded before calling the tokenizer.
- Earlier 0.0.6 work also expands live food and fuel planning, construction-capacity checks, medical context and the available colony choices. The release-readiness document separates tested outcomes from open regressions.

# 0.0.5 — Better shelter, live trade and responsive defense

- Added indoor-bed reassignment: when completed roofed beds are available, Laya can move colonists out of outdoor beds and sleeping spots. New real beds are planned inside finished rooms rather than scattered outside.
- Expanded recruitment preparation with a small prison plan, live rescue choices for downed neutral arrivals, and more explicit context for join opportunities, food and housing costs.
- Improved trader previews and compact trade context so Laya can compare actual affordable goods, prices and colony needs before buying or selling. The bridge re-checks live trade availability before committing an order.
- Tightened construction siting against existing rooms, blueprints and door access, and made early work priorities and survival trade-offs more visible to the model.
- Fixed ranged tactics that could leave shooters idle behind walls: the mod checks real line of sight, finds trap-free firing cells or advances in short steps, and regroups an isolated unarmed guard. Existing `AttackStatic` orders no longer count as active fire when a wall blocks the target.
- Improved desktop history loading and active-map state after a save reload. The English playtest log now records seven colony runs and a focused combat replay.
- Verification: 255 Python tests, a zero-warning RIMAPI 1.6 build, and a live two-squirrel manhunter replay. In that replay both shooters ultimately attacked and the wounded colonist was tended. It did not exactly reproduce the original two-gun wall obstruction; long-term colony growth remains unproven.

# 0.0.4 — Laya-directed choices, squad combat and the first promo

- Updated the local Laya SDK pin to 0.3.7. Decision input is checked against the actual tokenizer; large option sets use bounded comparisons so late options remain reachable, and one-option questions are resolved without calling the model.
- Kept Laya responsible for strategic trade-offs while the bridge validates live IDs, costs and normal-game commands. Current needs, risks and recent outcomes reach the model in compact context; decisions and relative option weights are recorded for inspection. The root checkpoint is **not** trained for reliable RimWorld play, and displayed weights are not success probabilities.
- Expanded combat to 36 situational tactics, including mixed melee/ranged groups, per-fighter melee roles, bounded kiting, short trap-free advances into firing range and regrouping. The model sees the opposing force and the risks of retreating or leaving fighters exposed; group orders and post-combat care have additional deterministic coverage.
- Extended procedural construction choices with verified wall materials, entrance direction, room character, resource and component costs, and seeded variations. The selected design is retained for execution instead of silently substituting a different plan.
- Added local decision feedback in the GUI for future training data; submitting a correction does not retrain the current checkpoint. Clarified the English in-game HUD and kept unequal yellow bars tied to actual model output.
- Added a 56-second promotional montage, four GIF previews in the README, the five original footage clips as optional release assets, and an honest architecture/evaluation document.
- 153 Python tests passed; the GUI asset validator passed, the updated C# RIMAPI build finished with zero warnings/errors, and fresh PyInstaller/Inno Setup packages were produced. This is not an exhaustive live-game combat benchmark. Autonomy is still experimental: use a copied save, and do not assume these improvements guarantee survival or victory.

# 0.0.3 — First-run model download and raid-response fixes

- The configuration assistant now downloads the required public root Laya checkpoint during setup. A missing cache is also recovered on launch; an unavailable network or incomplete download produces an explicit error. Model weights remain outside the installer and run locally after download.
- A dedicated `download-model` command fetches only the five required root files without loading the model into GPU memory or needing RimWorld.
- Raid staging and distant assaults no longer block ordinary colony work or keep defenders drafted all day. Laya can choose to equip capable colonists from available weapons before the enemy closes.
- Ranged focus fire is offered only when a shooter can reach the enemy. The roster and issued order exclude out-of-range shooters; unarmed colonists can choose a trap-free retreat instead of standing idle or charging into melee.
- Combat telemetry excludes passive distant hive occupants and exposes raid intent; short preemptive advances are reassessed when the enemy starts attacking. Wounded or reserved fighters are undrafted.
- 104 deterministic Python tests, GUI smoke checks and a C# build with no warnings/errors. Disposable live raids verified weapon pickup, staging, fighting and stand-down; this experimental autopilot does not guarantee colony survival.

# 0.0.2 — RimWorld Autopilot, hierarchical decisions and colony logistics

Development release focused on correcting the decision architecture and the survival failures observed in live colonies.

Highlights:

- renamed the product and repository to **RimWorld Autopilot**, while retaining Laya as the local decision model;
- redesigned dark fancy-cartoon GUI with semantic color tokens, rounded cards, animated buttons/orbit particles, a panoramic colony scene, original ImageGen emblem, setup illustrations and five coordinated navigation illustrations;
- protected 1240×800 minimum layout plus scrollable priority/settings pages, modern rounded history scrollbar and keyboard-visible button focus;
- local real-country flag artwork for Russian/English selection, with packaged-asset diagnostics instead of silent placeholders;
- complete Russian/English interface with friendly default explanations and a switchable raw technical view;
- persistent player guidance: eight priority weights, a personal note, peaceful preferences and an enforceable no-unprovoked-raids boundary;
- compact normal logs plus opt-in diagnostic snapshots in technical logging mode;
- heartbeat-based process health, so the GUI distinguishes loading, waiting, decision errors and a hung director instead of trusting PID existence alone;
- a closed or still-starting RimWorld/RIMAPI connection is reported as waiting for the game, not as a Laya decision-cycle failure;
- optional compact in-game HUD with thin, true-scale yellow probability bars, heavier labels above the fills, and an immediate hide switch in Settings;
- assisted animal feeding is offered only to downed or resting patients; a stale impossible feed order is skipped instead of trapping the director in an error loop;
- every rejected colony or event action enters a persisted 30-300 second bounded backoff and is removed from Laya's choices during that period so another valid response can be selected; unexpected combat and system cycle errors use the same bounded retry policy instead of hammering RIMAPI every two seconds;
- active combat orders are no longer replaced merely because pawns are walking or enemies crossed a five-cell boundary; Laya re-plans only for staging/attack transitions, target changes, drafting changes, casualties or material health loss;
- patient feeding now leaves enough time for the feeder to reserve food, walk and complete ingestion instead of reissuing the same order every few seconds;
- verbose mod descriptions and definition catalogs are summarized into a bounded model context, preserving hunger, patients, threats, skills and doctrine without exceeding Laya's tokenizer limit;
- doctrine application no longer fails when an income-strategy variable shadows the strategy module;
- Windows heartbeat publication tolerates transient GUI/antivirus file locks and can no longer terminate the director merely because the status file was being read;
- loading an older save discards future-timeline order markers, and zero-food/critical-hunger colonies immediately offer reachable wild-food harvests, safe hunts and the matching work priorities instead of idling behind stale issued-work flags;
- once food becomes available, a downed starving colonist receives a normal patient-feeding job while mobile colonists remain free to eat by themselves;
- a central decision guard that resolves a sole feasible action without calling Laya, guaranteeing that the model only receives choices with at least two real alternatives;
- standard dark/light Windows installer with custom portrait art, Program Files destination, optional desktop shortcut, temporary configuration assistant, registered Installed-apps entry and normal uninstaller;
- audited doctrine v2 with 30 strategic archetypes covering Core, Royalty, Ideology, Biotech, Anomaly and Odyssey;
- active-package filtering so unavailable DLC mechanics cannot be selected, while future/mod definitions remain discoverable through live catalogues;
- conditional doctrine cascade: domain → direction → compatible axes → selected economy product → mineral only for mining;
- doctrine-driven live research, architecture, fortification filtering and ending selection;
- expanded GUI doctrine panel with active DLC coverage, every currently valid direction, and probability history for every cascade stage;
- hierarchical Laya/Jev flow: domain → action family → action → only the selected action's parameters;
- exact construction-project and builder selection through normal RimWorld work givers;
- real beds after emergency sleeping spots, with skill and resource gates;
- distant human-corpse dumps, animal-carcass storage by butchering, graves, cremation, and Laya-selected corpse haulers;
- stone-chunk storage next to stonecutting;
- outdoor roads limited to stone flagstone; early paths are one cell wide;
- freezers are not placed without enough steel/components and either existing power or the resources for a generator;
- full pawn context for traits, visible injuries, missing body parts, pain, consciousness, movement, manipulation and sight;
- Laya-selected combat roster using that pawn context;
- optional prisoner-organ economy with explicit nonlethal/lethal plans and normal surgery bills;
- Ideology context plus a ritual-room plan using the colony's actual altar or ideogram;
- live profession catalog and profession-fit doctrine based on every colonist's skills, work restrictions and passions;
- passion-aware development plans: no flame 35%, small flame 100%, large flame 150%, plus Fast/Slow Learner and Too Smart context;
- Night Owl schedules with daytime sleep and flexible nighttime work/recreation;
- procedural architecture module with 17 functional programs and 24 distinct residential layouts, selected through program → style → variant nesting;
- room glow telemetry and Laya-selected lighting for dark work, medical and living spaces;
- hospitals that advance to hospital beds, vitals monitor and clean flooring when unlocked;
- throne-room planning driven by actual Royalty titles and unmet room requirements;
- additive workbench upgrade chains that retain the old bench until its researched replacement is constructed;
- a live building-definition catalog so DLC/mod construction is discoverable without hard-coding every Def;
- stockpile priorities now preserve RimWorld's complete 0–5 range, so Critical food/corpse zones work as intended;
- 82 deterministic Python tests, two GUI smoke tests and a zero-warning C# build.

The branch remains experimental. Use copied saves and review the GUI/overlay decision history.

# 0.0.1 — experimental public preview

First open-source release of an autonomous RimWorld colony director driven by the local Laya decision model.

Highlights:

- local inference; no remote gameplay service;
- normal RimWorld jobs and designations, with no spawning or instant construction;
- food, farming, storage, rooms, animals, health, research, industry, trade, caravans and long-term starflight planning;
- contextual combat handling for staging raids, insects and mechanoids;
- a separate combat-planning module with 28 tactics tied to live cover, doors, traps, turrets, mortars and fallback defenses;
- strict friendly-trap path inspection for every tactical reposition order;
- complete live psycast context and nested caster/ability choice with focus, cooldown, target and neural-heat validation;
- dynamic incident catalogue and an extensible event director covering combat, disease, fire, climate, crops, power loss, arrivals, resources, wildlife, psychic effects, quests, Anomaly events and unknown mod events;
- kidnapped-pawn tracking, rescue-quest acceptance and reserve-aware caravans to actual quest sites;
- autonomous visiting/orbital trader selection and normal reserve-aware transactions using current stock and departure time;
- Ancient Danger is treated as a sealed strategic site, not a raid, and verified threat auto-pauses are resumed after a decision;
- persistent doctrine covering settlement form, materials, economy, diplomacy, military emphasis and beauty;
- in-game decision overlay and Windows control center with exportable history;
- 50 automated Python tests and a reproducible modified RIMAPI source tree.

This is an experiment, not a promise of competent play. Back up your saves.
