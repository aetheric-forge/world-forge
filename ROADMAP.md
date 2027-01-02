# World Forge — Campaign Tools Roadmap

Proposed revisions for review • Original roadmap dated 2027-01-01

## Objective

Deliver a campaign management environment capable of running the first Istren campaign in Gloamford, with human and agentic participants. Build the campaign substrate before the virtual tabletop. The first playable release should support investigation, social interaction, exploration and manually adjudicated combat without requiring tactical maps.

## Architectural principles

- World-centric: shared world knowledge exists independently of any campaign.
- Campaign-centric: persistent campaign continuity exists independently of individual sessions and presentation interfaces.
- Mechanics-agnostic: narrative state is independent of the rules used to adjudicate actions.
- The table is a projection of campaign state, not its owner.
- Human and agentic clients use the same authorized application capabilities. MCP and web interfaces must not bypass domain invariants.
- Distinguish established truths, unresolved questions, beliefs, rumours and discoveries. Do not assume that a subject is wholly public or wholly secret.

## Phase 0 — Inspect and reconcile

Inventory existing domain models, application services, persistence, migrations, authorization, institution boundaries, web routes and MCP capability registrations. Identify existing campaign-related abstractions and reuse them where appropriate. Document gaps and dependencies; do not create parallel services or replace working infrastructure merely to match this roadmap.

Compare the shared checkout, including uncommitted files, with current main. Record which decisions in DESIGN.md are implemented, which remain proposals and where the code differs. Preserve local work. Resolve conflicts with the architect before changing domain boundaries.

Use the documented design as the starting point.

- Game Room belongs within World Forge. Campus participation, world access, GM appointment, campaign assignment and character control are separate checks.
- A campaign inherits independent creative and historical revisions and chooses a starting moment. Identify how to preserve those revisions and what migration existing worlds need. Document how archival, migration and cleanup will preserve every revision a campaign references for its lifetime.
- Campaign outcomes stay local. Future contributions to shared history require explicit review. Defer the review workflow until after first play.

Deliverable: repository-grounded implementation plan, proposed domain boundaries, migration implications and incremental acceptance tests.

## Phase 1 — Prepare Gloamford

The recent Istren authoring session confirmed MCP reads for classifications, relationship types, relationships, questions and decisions, but did not expose corresponding authoring operations. Check both source and deployed capability registrations. List the operations required to prepare the Gloamford investigation. Limit all work below to those prerequisites. Track remaining authoring gaps separately so they do not delay campaign creation.

- Fill only the identified gaps in classifications, relationships, questions and decisions.
- Expose appropriate web and MCP operations over existing application services.
- Preserve existing authorization, ownership, revision checks, idempotency and lifecycle constraints; follow established command/query conventions.
- Provide searchable subject references, relationship navigation and calendar access.

Acceptance: an authorized contributor can prepare the Gloamford investigation using the listed prerequisites through web and MCP. Unauthorized or stale writes fail predictably. Other authoring gaps do not block Phase 2.

## Phase 2 — Campaign foundation

Implement or complete campaign creation, lifecycle, world association, participant membership, GM/player permissions, character association and campaign chronology. Reuse existing Campus identity and participation abstractions where applicable.

Follow the first-campaign approval process in DESIGN.md. Approval appoints the proposer and assigns them as the first GM. An appointed GM can create subsequent campaigns in readable worlds. Require an active appointment and campaign assignment for GM actions. Revoking the appointment must preserve the campaign for reassignment.

Pin the creative workspace revision and history revision separately from the starting date. Resolve inherited subject references against those revisions. Retain referenced revisions and their dependencies for the campaign’s lifetime. Preserve stable references or migrate them with a verified mapping. Never silently substitute the latest revision. Keep preparation separate from events that have occurred. Track campaign-specific facts and mutable character/NPC state separately. Establish a campaign clock using the world's calendar; support explicit advancement and persistence across sessions.

Acceptance: create a campaign in Istren, associate participants and characters, select Gloamford as the starting location and establish an in-world date. Reopening the campaign preserves state. In a test world, edit a parent subject and add a historical event after campaign creation. Neither change should appear in the campaign automatically. Archive the source world, then migrate it. After each step, reopen the campaign and verify that inherited subjects and history still resolve to the same pinned content. Verify that a revoked GM cannot advance time through web or MCP.

## Phase 3 — Knowledge and disclosure

Model campaign knowledge at the level of individual disclosures or assertions, not a single visibility flag on a world subject. Support GM-only, party-wide and individual disclosures, including rumours and uncertain or contradictory claims. Keep provenance and references to relevant subjects where appropriate.

Record each disclosure with its exact wording, source revision when available, speaker, recipients at that moment, campaign time and recording time. Preserve the original excerpt in each recipient’s journal under that journal’s permissions. Recheck access to live links on every use. Record ordinary corrections as new disclosures alongside the original. Withdrawing source access leaves delivered excerpts intact. Exceptional removal of an improperly disclosed message requires a separate, authorized administrative action. Audit the actor, reason and message identifier without copying the sensitive text into the audit record. Keep personal annotations private unless explicitly shared.

Enforce access at the application/query boundary, including search, relationship traversal, exports and MCP responses. Do not rely on hiding UI elements. Ensure a player cannot infer hidden information from unauthorized response fields or counts.

Acceptance: the GM can reference the Hollow Bell and its world description while revealing only reports of strange sounds to the party and a private inscription to one character. Repeat the test through web and MCP as the GM, the recipient and another player. After correcting the source and withdrawing source access, verify that the recipient retains the original message and loses access to the live source. Verify that an ordinary correction leaves both messages visible. In a separate test, deny unauthorized removal, then confirm that administrative removal of an improper disclosure hides its contents from recipient journals, searches, exports and MCP responses. These illustrative disclosures must not create new canonical Istren lore.

## Phase 4 — Adventure and session management

Keep a chronological record of accepted outcomes alongside current state. Capture actor, affected subjects, campaign time, recording time and unresolved consequences. Link actions to their resolutions. Commit each accepted outcome, all associated state changes and its journal entry atomically. A retry must not duplicate an outcome, and concurrent GM resolutions of one action must commit at most once. Apply disclosure rules to the journal and any summaries.

Support adventure preparation with hooks, locations, NPC references, potential encounters and GM notes. Avoid forcing a linear plot or predefined outcome.

Provide session lifecycle, current scene, scene participants and location, action/outcome recording, chronological journal, campaign clock advancement and persistent consequences. Distinguish preparation from events that actually occurred. Allow manual adjudication without requiring a rules engine.

Acceptance: prepare a Gloamford investigation, open a session, interview NPCs, record discoveries and decisions, advance time, close the session and resume later with continuity intact. From the journal, recover who learned what, when the scene occurred and which consequences remain open. Verify that an unused encounter never appears as history. Inject failures between writes and reopen the campaign. No partial outcome, state change or journal entry may survive. Retry the same operation and verify that all three commit exactly once.

## Phase 5 — Bring the playable workspace together

Deliver web controls with each earlier phase. In this phase, connect them into a single workflow and test a complete session using existing web conventions.
- Campaign overview and roster.
- Searchable world reference and subject navigation, permission filtered.
- Adventure preparation and GM notes.
- Current scene and session controls.
- Campaign calendar/clock and journal.
- Character and NPC campaign state.
- Player-facing discoveries and private knowledge.

Optimize for conversational and investigative play as well as combat. Avoid duplicating authoritative state in frontend components. Tactical maps and tokens can later become additional views of the same underlying state.

Acceptance: a human GM and players can conduct the Phase 4 scenario through web tools without editing the database or relying on developer-only interfaces.

## Phase 6 — Playtest agent participation

Exercise the MCP capabilities delivered in earlier phases in a sustained playtest alongside a human GM and player. Support context retrieval, action proposals, manual or delegated adjudication and recording approved outcomes. Distinguish proposals from committed events. Enforce participant identity, authorization and disclosure boundaries; do not give agents implicit GM privileges.

Acceptance: an authorized agent can participate in the Gloamford scenario using the same application services as the web client, without leaking GM-only information or bypassing concurrency and lifecycle rules.

## Phase 7 — First playable campaign

Run a real Istren campaign beginning in Gloamford. Exercise social investigation, exploration, discoveries, time progression and at least one manually adjudicated encounter. Capture friction, defects and missing capabilities; prioritize improvements based on actual play.

The acceptance target is a coherent campaign that survives multiple sessions, not a feature-complete VTT.

## Deferred scope

Automated combat engines, tactical maps, dynamic lighting, elaborate ruleset-specific character builders, procedural adventure generation and autonomous narrative orchestration. Introduce ruleset adapters when concrete requirements justify them; do not make a ruleset the owner of narrative continuity.

## Delivery guidance

Implement small tested vertical slices. From Phase 1 onward, deliver essential web and MCP operations together. For each increment, test the same allowed and denied actions through both clients using equivalent identities and compare the visible results. Keep web and MCP clients aligned with shared application services. Add authorization, disclosure, persistence, concurrency and regression tests alongside each slice. Follow repository conventions and existing deployment/migration procedures. Run all acceptance scenarios against isolated fixtures, including those named for Istren and Gloamford. Reserve the live campaign for actual play in Phase 7. Report blockers, architectural decisions requiring approval, and acceptance evidence before advancing to dependent work.

This roadmap is a proposed direction, not a verified inventory of the repository. Phase 0 is mandatory before committing new domain boundaries.
