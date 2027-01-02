# Genesis workspace

Open a Genesis world from the catalogue. Campus readers can search names and summaries, filter classifications, follow connections and explore questions by state. Workspace content, including answers and reasons, is visible to every reader of the world. Do not put private Library material in those fields. Library associations await permission-aware discovery, display and navigation.

## Working together

Request a Human Principal through **My institutional identity** on Campus if necessary. Request World Forge participation separately. The host checks the Creator grant for founding and the Contributor grant for editing the target world. Both require active participation. Browsing requires a separate Reader grant for the target world or the institution. Founding retains the institution-wide Reader prerequisite. Foundership and External Relations admission confer no editing privileges.

Create a subject with just a name. The subject dialog accepts a summary of up to three lines (250 characters total), comma-separated classifications and Markdown details with a preview. Attach up to ten PNG, JPEG or WebP images totaling 10 MiB. Images appear in a gallery visible to all world readers. Save the subject to apply additions or removals. Markdown supports HTTP and HTTPS links. Raw HTML and embedded remote images are disabled.

Use **Edit connection** to change the other subject, relationship or direction. **Remove** asks for confirmation and leaves both subjects intact. **Edit relationship** changes the wording everywhere that type is used in this world. To rename an unused type, choose it under **Connect** and edit its wording.

 Namesakes are valid. From a subject, choose **Connect**, select either wording of a relationship or define one, then search for an existing subject or explicitly create another. Symmetric connections have one wording. Classification and relationship vocabulary belongs to the world.

Ask a question about the world or select multiple subjects. Open invites exploration, Deferred postpones it, Reserved deliberately preserves uncertainty and Resolved records an answer. Explain every transition into or out of Reserved. A resolution can keep a concise answer separate from its rationale. History retains both after reopening. None of these actions establishes what inhabitants know.

Contributors can use **Edit question** to change wording and related subjects while keeping the current state and decision history. **Delete question** requires confirmation and removes the question from all workspace views. The database retains its history and deletion credit. Deleted questions no longer prevent subject deletion.

## Storage and retries

Existing worlds are unchanged. The scoped database adds subjects, classifications, relationshipTypes, relationships and creativeQuestions. The first authorized write checks MongoDB hello and establishes indexes. The database user needs index creation privileges. Both infrastructure overlays declare MongoDB 8.0.13 replica sets. Inline creation uses a transaction on transaction-capable replica sets. Transaction failures never downgrade to nontransactional writes.

On standalone servers the subject is inserted first. The subject is valid independently if the connection fails. Retry the unchanged submission in the same form. The operation identifier, creator and original request fingerprint allow resumption without overwriting subsequent edits. After a lost session, search for the subject and connect it explicitly. A new submission may intentionally create a namesake. Edits and state changes compare revisions. Refresh after a conflict and reapply the intended change. Under **Edit subject**, check the short ID and creation time before confirming **Delete subject**. Only subjects without connections or questions can be removed. The database retains the entry and deletion credit.

The first version reads one world's workspace into memory. Pagination, finer audiences, proposals, historical timelines and knowledge perspectives are deferred.

## Verification

Run the existing WorldForge.Tests project serially. Two optional integration tests require disposable loopback MongoDB instances, an initialized replica set on 37027 and a standalone on 37028. Set GENESIS_TEST_MONGO=1 only for these fixtures. Tests create randomly named databases, use a collection validator to force a failed connection and drop their own databases afterwards.

For a manual walkthrough, create a village and define contains / inside. Create a mill inline and navigate back to the village. Rename the mill, then ask a question about both. From a second contributor account, reserve, resolve and reopen it. Check history from each subject and the global question list. Confirm a reader sees the same content without write controls.

## Scoped access and Campus integration

The browser resolves a verified Campus caller for each operation through
`WorldForge.Caller`. The MCP host resolves participation when it dispatches
each request. Keep the resulting `WorldAccess` inside that invocation.
Never bind actor fields from operation arguments. Participant IDs select
grants, principal IDs identify contributions, and the verified browser
scheme and external subject establish founding provenance.

The parameterless `world-forge.worlds` query remains the catalogue entry point.
Discovery checks for a current Reader assignment without returning any
targets. Invocation recomputes the union of effective scopes. Browser search
runs over this filtered list. Direct reads check the canonical ID separately.
The catalogue spans all phases. Opening a workspace, including fetching
images, requires Genesis. Revoking Contributor leaves an authorized Reader
with a read-only workspace. Revoking Reader blocks edits as well.

The test-only subject handlers in `ScopedGenesisTests` exercise a flat
projection and a revision-checked save. Keep the subject ID stable for a
creation retry. On an edit conflict, read the current version, reconcile the
draft, and explicitly submit its new expected revision. A readback observes
current state and may include a later writer's changes. The fixture preserves
omitted details and images and replaces labels explicitly.

## Campus queries

Use the prefix `world-forge.` for each name below. Start with `worlds` and
pass a Genesis world ID as `world` on every subsequent call. Both the policy
and the handler check the current Reader grant and phase. An inaccessible,
missing or non-Genesis world gets the same denial. A missing, deleted or
foreign subject or question returns `Unavailable` within an authorized world.

| Query | Additional arguments | Result |
| --- | --- | --- |
| world | None | ID, name and premise |
| subjects | Optional search | IDs, names, summaries and revisions |
| subject | id | One subject including Markdown details, classification IDs and createdByCaller |
| classifications | None | Classification IDs and names |
| relationship-types | None | IDs, forward and inverse wording, symmetry |
| relationships | None | Connection IDs, endpoints and definition IDs |
| questions | None | Question IDs, text, state, subject IDs and revisions |
| decisions | id of question | State, answer, reason and UTC time, oldest first |

All lists in this table accept an optional nonnegative 32-bit integer
`offset` and return up to 25 rows. Start at zero, advance by 25 and stop
at a short page. Invalid offsets return `InvalidOffset`. Subject search
matches literal case-insensitive text in names or summaries. More than
120 characters or control characters return `InvalidSearch`. Subjects sort
by name then ID. Other lists sort by ID except decision history. Pages are
live reads and can shift during edits. No media bytes, founder or actor
identities or internal request data are exposed by these queries.

## Campus commands

Use `campus_execute` with institution `world-forge`, the full capability
name below and a `command` object. Supply a fresh hyphenated UUID string as
`operationId` for each intended command. The gateway assigns a separate
correlation to each call. Never send credentials or actor fields in the object.

| Capability | Required fields besides operationId | Optional | Effective grants |
| --- | --- | --- | --- |
| `world-forge.found-world` | name, premise | None | Institution-wide Reader and Creator |
| `world-forge.create-subject` | world, name | summary | Reader and Contributor on the same Genesis world |
| `world-forge.update-subject` | world, id, expectedRevision | At least one of name, summary, details | Same grants and original principal and participant |

Names have 1–120 characters. A premise has 1–4000 characters. Use a
single-line subject name and at most 250 characters across three summary
lines. Discovery offers subject creation if at least one Genesis world
is covered by both grants. The requested target is checked independently.
Founding conveys no contribution rights.

The creation receipt contains `operationId`, `id`, `world`, `principal`
and `participant`. The latter two are the caller's own Campus IDs. For a
new world, id equals world. New founding records keep the verified issuer,
subject and authentication scheme. Genesis credit records both Campus IDs.
The subject query returns `createdByCaller` only as a boolean. It is true
when the stored creation credit matches both caller IDs. Older records
without participant credit return false.

After a timeout, retry with the same UUID, command, actor, target and
content. The document ID is derived from the principal, participant,
capability, target and UUID. MongoDB enforces uniqueness on insert. An
identical retry returns the original creation receipt even after a later
edit. Different valid content under that key returns `OperationConflict`.
Changing target, actor or operation starts a separate creation. Invalid
IDs return `InvalidOperationId` and domain validation returns `InvalidInput`.
Permission checks apply to retries. A receipt confirms creation, not the
current revision. Use `world-forge.subject` to read current state. A retry
never replaces or restores a subject. Existing browser edits still compare
revisions. No deletion or lifecycle command is exposed.

### Updating a subject

Use the canonical world and subject IDs from the queries above. Read
`world-forge.subject` first. Only the original principal and participant
can edit through Campus. Older records missing either credit are ineligible.
Each invocation, including a retry, requires active participation, both
grants and a Genesis world.

Pass the current positive 32-bit revision as `expectedRevision`. Omitted
fields are preserved. Nulls, unknown fields and empty patches are invalid.
The creation limits apply to name and summary. Details accept up to 50,000
characters of Markdown without trimming. Empty summary or details clear
that field. Name cannot be blank. No other subject content is editable.

The receipt adds integer `revision` to the creation receipt fields. A change
advances the revision once. A normalized no-op records an immutable receipt
at the existing revision without changing the last editor or timestamp.
On `RevisionConflict`, reread, reconcile and submit with a fresh UUID.
Missing, deleted and foreign subjects return `Unavailable` for new edits.
Insufficient credit or grants deny access.

After a timeout retry exactly the same command, including the original
revision. The operation key covers both actor IDs, capability, world and
UUID. The fingerprint covers subject ID, expected revision and each raw
patch value, distinguishing omission from clearing. Reuse with different
input under that key returns `OperationConflict`. An authorized identical
retry returns its original receipt even after later edits or deletion.
A replay never restores a subject.

### Update storage and rollout

Use a transaction-capable MongoDB replica set. Standalone deployments
return `TransactionsRequired` for edits. There is no nontransactional
fallback. Provision the unsharded `operationReceipts` collection before
rollout if the server or service account cannot create it in a transaction.
The default unique `_id` index enforces operation uniqueness. Grant read
and insert access to receipts. Keep them indefinitely without TTL and
back them up with subjects. No subject backfill is required.

The transaction uses snapshot reads and majority commit. Each receipt
records the actor, UTC time, target, original and resulting revisions,
changed field names and request fingerprint. It does not store the draft.
Publish the updated plugin and institution manifest together. Verify
discovery and a read/edit/read cycle on disposable data before rollout.

## World calendars

Choose **Calendars** in a Genesis workspace. Select a calendar or choose **New calendar**.
Enter ordered weekday names on separate lines. Each month line contains a name, a vertical bar
and its day count. For a season use `Name | 2/1 | 3/4` with month/day endpoints.
Endpoints are inclusive. A season ending earlier in the year wraps across the year boundary.
Use **All events** to find a series outside the current month. Selecting an occurrence
opens the series. Editing changes the entire series.

Month, day and weekday numbers start at one. The epoch names the beginning of the specified
first year. Its first day falls on the specified weekday. Earlier years are allowed.
Years are signed 32-bit integers. With **Skip year zero**, year −1 immediately precedes 1.
The sum of month lengths determines the year length. Weeks continue through all boundaries.
There are 1–128 weekdays, 1–512 months of 1–4096 days each and up to 512 seasons.
No intercalation, leap rules, astronomy or mapping to real-world time is implied.

A one-time event occupies its start day through its optional inclusive end. Recurring
events occur on individual matching days inside those bounds, indefinitely if there
is no end. Monthly rules skip short months. Annual rules must identify an existing
month and day. Weekly rules use the continuous weekday cycle. Only the series is stored.
Events may reference up to 100 distinct live subjects in the same world. Remove those
references before deleting a subject.

### Storage and integrity

The scoped MongoDB collections are `calendars` and `calendarEvents`. Writes require a replica
set and share the subject operation receipt collection and snapshot/majority transaction helper.
Every changed event increments its calendar's internal EventVersion in the transaction.
This serializes first-event creation with concurrent structural edits without changing
the calendar author's visible revision. Once populated, a calendar retains its weekday
and month lists (including names), epoch year, year-zero policy and first weekday.
Changing them returns MigrationRequired. Name, description, epoch label and seasons remain editable.
There is no migration or series deletion command in this version.

Event transactions also maintain CalendarLinks on subjects. Subject replacement compares
that count and deletion requires zero or missing, closing races with event creation.
Deploy all writers together so older whole-document replacements cannot discard counts.
The browser loads the world's series in memory. Campus range queries expand on demand,
ordered by event ID and then by date. Large calendars may need more selective reads
and an occurrence index in a future release.

## Campus calendar capabilities

All names have the `world-forge.` prefix. Every call requires active participation and
Reader on the Genesis world. Writes also require Contributor. Only the original principal
and participant together may update their calendar or event. A contributor can add an
event to a calendar created by another contributor. Detail results include createdByCaller.

| Query | Parameters | Result |
| --- | --- | --- |
| calendars | world, optional offset | id, name, revision, daysPerYear |
| calendar | world, id | Calendar summary plus description, definition and createdByCaller |
| calendar-events | world, calendar, optional from and to, optional offset | id, name, revision, occurrence |
| calendar-event | world, id | id, calendar, name, summary, details, rule, revision and createdByCaller |

Lists take a zero-based offset and return up to 25 rows. Without bounds, calendar-events
returns one row per series with empty occurrence. Supply both bounds as JSON strings
such as `{"year":2,"month":1,"date":3}` for dated rows. The inclusive range must contain
1–4096 days. Each occurrence is a date JSON string.

| Command | Required fields |
| --- | --- |
| create-calendar | operationId, world, name, description, definition |
| update-calendar | Same as create-calendar plus id and expectedRevision |
| create-calendar-event | operationId, world, calendar, name, summary, details, rule |
| update-calendar-event | Same as create-calendar-event plus id and expectedRevision |

Use canonical IDs, a nonempty hyphenated UUID operationId, and a positive integer
expectedRevision for full replacement. The calendar of an event is immutable.
All other fields are strings. Empty description, summary and Markdown details are valid.
Use a single line up to 120 characters for names, up to 250 characters over three lines
for summaries and up to 50,000 characters for details or description.

The Campus primitive contracts carry structured fields as JSON strings. Serialize each
of the following example objects once into the corresponding string parameter.

**definition**

```json
{"weekdays":["Ash","Birch","Elm"],"months":[{"name":"Rain","days":8},{"name":"Mist","days":5}],"epoch":"Founding","firstYear":1,"firstWeekday":2,"skipYearZero":false,"seasons":[{"name":"Flood","fromMonth":1,"fromDay":6,"toMonth":2,"toDay":2}]}
```

**rule**

```json
{"start":{"year":1,"month":1,"date":1},"end":null,"frequency":"monthly","weekday":null,"month":null,"date":7,"subjects":[]}
```

Use empty arrays for absent seasons and subject links. skipYearZero defaults to false.
Include all rule keys. Set unused selectors to null. Use no selectors for once,
weekday for weekly, date for monthly and both month and date for annual.

Successful commands return operationId, world, id, principal, participant and revision.
Retry unchanged input with the same UUID to recover the committed receipt.
Different input under that key returns OperationConflict. No-op updates keep the revision.
After RevisionConflict read the detail again, reconcile and use a fresh UUID.
TransactionsRequired means the database cannot provide the required atomicity.

### Creative question commands

Both commands require Reader and Contributor access in Genesis, a transaction-capable
replica set, world ID and a fresh operationId UUID. Retry unchanged input with the same UUID.
Read questions after RevisionConflict and use a new UUID for a revised decision.

- world-forge.ask-question takes text (one line, up to 500 characters) and subjects
  (an array of active subject IDs from this world, or an empty array). It returns revision 1.
- world-forge.decide-question takes id, expectedRevision and state (Open, Deferred,
  Reserved or Resolved). Supply reason when entering or leaving Reserved and answer
  only when resolving. Read decisions for history. A successful transition increments
  the revision once, including when the response is lost and the caller retries.

### Relationship commands

Use the same Genesis contributor, replica set, world and operationId requirements as
question commands. Read relationship-types first. Both commands return creation receipts.

- world-forge.define-relationship takes forward and inverse wording and a symmetric
  boolean. Use identical wording for symmetric links. Matching wording returns the
  existing definition ID, including legacy IDs.
- world-forge.connect-subjects takes from, to and definition IDs and an inverse boolean.
  Set inverse to true to reverse directional wording. Symmetric links use stable ID order.
  Read relationships to see stored orientation. A separate submission of an existing
  edge returns AlreadyConnected. Retries with the original UUID return the original receipt.

### Assigning classifications

world-forge.assign-classification requires the same principal and participant who
created the subject, Reader and Contributor grants, and a transaction-capable replica set.
Supply operationId, world, id, expectedRevision and name (one label without commas).
The command adds a label without replacing any existing memberships. It reuses the
browser's case-insensitive label identity. An existing membership returns the current
revision unchanged. Read subject and classifications to resolve IDs to names.
Existing collaborative browser editing is unchanged.

### Gloamford preparation walkthrough

Run GloamfordPreparationRoundTripsBetweenCampusAndBlazor with GENESIS_TEST_MONGO=1
and the disposable loopback replica set described above. The test creates a randomly
named database and drops it on disposal. No live world ID or service token is required.

The test invokes Campus contracts to prepare a location, witness, bell, relationship,
classification, linked question and dated interview. A different contributor uses
Blazor component events to search for the witness, follow the link, resolve the question
and open the interview. Campus then reads the decision and reopens the question.

For deployment verification, align the Web and Admin pins with the merged implementation,
rediscover world-forge capabilities as a Contributor, and verify all five new commands.
Repeat the walkthrough in an isolated test world. Check Reader-only denial and confirm
that Creator access is unnecessary. Never use live Istren for the fixture.

## Creative workspace boundary

The browser opens one `ICreativeWorkspace` per Genesis editor through
`ICreativeWorkspaceFactory.ForGenesis(worldId)`. WorldDetail keys the editor by
world and subject deep link. The editor keeps its target across operations.
It holds no grant snapshot. Genesis still resolves access on each operation.
A reader can browse the same material after losing Contributor access, and
losing Reader access prevents subsequent reads, including image requests.

The contract covers subjects, classification labels, images, connections,
relationship vocabulary, questions and decisions. It currently has one
implementation. No new collections, identifiers, role assignments or migration
are required. The existing item revisions still govern optimistic edits.

Campus subject creation uses the same bound save path. Campus subject updates
and classification assignment retain their stricter author checks. Do not
route these through the browser save method. The calendar panel keeps its
own service. A future private workspace needs its own access policy, link
resolution and filtered reads before it can display any Genesis references.

### Write inventory for immutable revisions

| Write path | Changes that must stay consistent |
|---|---|
| GenesisWorkspace.SaveSubject and DeleteSubject | Subject content, labels, image bytes, attribution and deletion markers. Preserve inline creation with Connect, including standalone retry behaviour. |
| GenesisWorkspace.Define, Connect, EditConnection and Disconnect | Wording, stable definition IDs, directed endpoints and removals. A deleted edge cannot be reconstructed from the current collection. |
| GenesisWorkspace.Ask, EditQuestion, Decide and DeleteQuestion | Subject references, state, ordered decision history and soft deletion. |
| SubjectUpdates.UpdateSubject and Authoring.ApplyChange | Campus patches and commands, including their transaction receipts. A retry must never append a second workspace revision. |
| CalendarStore.SaveCalendar | Calendar definitions and event rules, event version and subject CalendarLinks counters. A link counter can change independently of the subject revision. |

Before enabling campaign pins, capture a consistent baseline across these
writers. Include images separately from the editor's Atlas projection, which
omits image bytes and filters deleted entries. Verify recovery from an interrupted
import and repeatability after a source edit. Decide how to preserve standalone
Genesis writes before requiring a transactional commit across collections.

### Phase 2B · Revision 1 rehearsal

`GenesisBaselineStore` is an internal migration component. No startup task,
browser route or Campus command invokes it. Its records contain raw authored
material, including deleted content. Keep them outside participant queries.
The actor string records the migration operator. A future invocation path must
authenticate and authorize that operator before calling the store.

Capture requires a MongoDB replica set supporting snapshot transactions and
collection creation in transactions. Standalone Genesis remains usable. The
store refuses capture there before writing anything.

- Each Genesis world can have one revision 1. Capture reads subjects (including
  image bytes), classifications, relationship types, connections, creative
  questions with decisions, calendars and calendar events in one snapshot.
  Catalogue metadata, grants and operation receipts remain in their original
  stores. This baseline cannot restore a whole institution.
- A single majority transaction inserts ordered BSON fragments of up to 4 MiB
  in genesisBaselineParts and a header keyed by world ID in genesisBaselines.
  The header includes the migration operation, actor, time, counts, format and
  SHA-256 digest. Retrying with the same actor and operation returns the same
  header. Another submission cannot replace it. Earlier history remains unknown.
- Retain the complete header as the pin. Archive and migrate both collections
  together, preserving IDs and bytes. Reopen the copy with the original pin and
  verify counts and digest before switching readers. A missing or modified part
  must fail verification. Reopen never consults current Genesis records.
  The store exposes no update or cleanup operations. Database-level retention
  controls and campaign dependency tracking are still pending.

**Before live use** rehearse with representative data volumes. Capture must fit
one transaction and verification currently materializes the complete workspace.
Pause and drain all Genesis writers for cutover, including multi-step saves.
Keep them paused until revision-aware writes can take over without a gap.
A snapshot alone cannot prevent a write between baseline capture and cutover.
Do not run a production import until migration authorization,
retention and recovery procedures are in place.

The GenesisBaselineTests fixture uses isolated databases to exercise migration,
post-capture edits, concurrent retries, failure after fragment insertion,
standalone refusal and missing or altered data.

### Phase 2B.2 · Append-only creative revisions

`CreativeRevisionStream` is internal storage for Genesis authoring history.
Only activated workspaces append to it. No import, automatic
capture, migration or new capability runs when this code is deployed.

The starting pin identifies the world, revision 1 and a digest of the complete
baseline header. Each later pin identifies an immutable commit and its predecessor.
A commit records the principal and participant, operation UUID, recording time
and an ordered list of changes. Each change supplies the collection and target ID
plus the complete BSON after the edit. A null document records physical removal.
Preserve a soft deletion as a document including its deletion credit.

- Initialize the unique world/revision and world/operation indexes before opening
  a writer transaction. Advance only from the current pin. One operation may
  affect multiple records in a single revision. Reusing its UUID requires the
  same predecessor, identities and ordered BSON content, including field order.
  Retries must reuse original values, including generated timestamps.
- The commit in creativeCommits and payloads in creativeCommitFragments share
  one transaction. Payloads use immutable keys by world, revision, change and
  byte offset. Each document and the commit metadata must fit MongoDB's 16 MiB
  limit. Payload fragments are at most 4 MiB. Full documents duplicate unchanged
  fields, including images. Measure storage growth before production cutover.
- Retain both collections with the baseline header and parts. Read verifies
  the stored baseline header, chain, content digests and final pin, returning
  complete changes through the requested revision. Use GenesisBaselineStore.Reopen
  separately to verify and load the starting content. Reads currently materialize
  the requested range. Historical reconstruction is planned for 2B.4.

### Phase 2B.3 · Revision-aware authoring

Revision tracking is opt-in per Genesis world. Capturing a baseline alone does
not activate it. There is no startup migration, administrative endpoint or
automatic cutover. The internal activation method is exercised in disposable
fixtures. Production migration still requires an authorized operator and the
recovery work in 2B.4.

**Cutover condition.** Pause and drain every writer, including older deployed
binaries, before capture and keep them stopped until activation is verified.
RevisionAuthoring.Activate reopens the baseline, checks the complete contents
of all seven collections in a snapshot and rejects stale data or an existing
stream. This comparison cannot exclude concurrent legacy writes by itself.
A stale rehearsal baseline cannot be overwritten. Rehearse in a disposable copy.

Activation creates creativeActivations (the starting pin) and creativeHeads
(the current pin) together. Retain both with the baseline, stream and projection
collections. A missing head with a surviving activation blocks edits. Losing
both markers makes a world indistinguishable from an unconverted world.
Validate the inventory before reopening a restored database to writers.
Never roll an activated world back to a binary that ignores these markers.

**Write behaviour.** Active worlds require a transaction-capable replica set.
Each successful edit collects affected IDs, reads complete post-images in the
same transaction and records physical removals explicitly. The transaction
includes the projection, any Campus receipt, the revision and the head update.
The current contributor and actor identity are checked again before append.
Concurrent writers contend on one head per world. A write conflict retries
the transaction with fresh item checks. Inline creation and linking share one
revision, as do calendar events, calendar counters and subject link changes.

Campus receipt keys supply actor- and capability-scoped stream operation IDs.
Receipt replays and unchanged Campus submissions with no stored content change
do not advance the stream. Browser edits use a stable ID for the duration of
the transaction retry loop and preserve existing creation IDs and optimistic
edit checks across submissions. Worlds without activation keep existing
standalone and replica-set behaviour. Application identities need read access
to tracking metadata even before activation.

RevisionAuthoringTests compare replayed records with stored BSON, including
soft deletions and indirect changes. GloamfordTests runs both with tracking
disabled and with activation after initial subject creation.
