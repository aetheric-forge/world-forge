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

The parameterless `world-forge.worlds` query is the only published operation.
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

For Increment 3, scalar fields and string arrays cover subject summaries
and IDs. Return related records through separate bounded queries where
possible. Embedded relationship objects or ordered decision records with
their own authors and timestamps would require nested types or separate
projections. No transport change is needed for this proof.
