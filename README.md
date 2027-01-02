# World Forge

*Where worlds take on a life of their own.*

The World Forge is an institution of the Aetheric Forge for collaborative creation, exploration and evolution of persistent fictional worlds capable of enduring independently of their founders. A world is the primary organising entity. Games, campaigns, stories, geography, lore, inhabitants and other creative endeavours belong within worlds, not the reverse.

## Institutional bootstrap

The initial release provides an authenticated world catalogue, founding workflow and world detail view. Every world has an independent identifier, founding premise and authenticated founder provenance; it begins in Genesis. Incubation, Emergence and Continuity are named lifecycle phases, not yet transitions or governance mechanisms. Foundership is attribution, not perpetual authority. The catalogue shows each participant the worlds they can read. Genesis supports collaborative editing through Campus participation and the contributor policy. See [Genesis workspace](GENESIS.md) for the creative workflow, storage and verification. Stewardship, canon resolution, contributions, simulation and the Game Room are subsequent design work.

World Forge owns its world registry in an institution-scoped MongoDB knowledge resource, using the provisioner's existing MongoDB resource model. Library remains the canonical knowledge institution; World Forge does not copy or modify Library records. No campaign is required to found a world.

## Build

    git submodule update --init --recursive
    dotnet test tests/WorldForge.Tests --configuration Release
    dotnet publish WorldForge.Web --configuration Release

The Razor module exposes the standard institution plugin package and authenticated routes under /world-forge. It is independently pinned in the Campus module registry, with institution and binding documents under institution/.

Campus enables the module using WorldForge__Enabled=true when scoped MongoDB configuration is available. WorldForge__MongoDb__Host, Port, DatabaseName, Username, Password and AuthenticationDatabase are institution-owned settings (use the existing provisioning process; do not commit credentials). The binding provisions the forge-worlds database. The initial admin catalogue entry provisions that resource; installation-specific consumer delivery and host activation are a separate operational step.

## Campus operations

See [Genesis calendar capabilities](GENESIS.md#campus-calendar-capabilities) for the four calendar queries, four commands, date ranges, recurrence rules and retry examples.

The factory publishes [read-only Genesis queries](GENESIS.md#campus-queries) alongside the `world-forge.worlds` query through its institution template and query contract. It requires active World Forge participation and a current Reader grant. An institution grant lists all worlds. Otherwise the query lists only the union of readable worlds. Results contain only world ID, name and lifecycle phase.

[Genesis preparation commands](GENESIS.md#creative-question-commands) let contributors open and decide questions, define relationships, connect subjects and assign classifications to their own subjects. These commands require a transaction-capable replica set. See the [Gloamford fixture](GENESIS.md#gloamford-preparation-walkthrough) for verification.

The same factory registers [founding, subject creation and author-only subject editing](GENESIS.md#campus-commands). Subject updates require a transaction-capable MongoDB replica set and retain durable operation receipts. A caller needs the corresponding write assignment in addition to Reader.

Game Room belongs to World Forge. Future campaign and session operations use the same institution and World Forge participant identity, with separate campaign roles and visibility rules. No Game Room operations are advertised by this pilot.

Proposed Keycloak groups for Game Room are `world-gm` and `world-player`. Treat them as eligibility only. Require an active assignment in the specific campaign before returning GM material or a player's private character information. Neither group implies creator or contributor access. Neither group is provisioned or checked by the catalogue pilot.

## Participant grants

The Forge owns the `worldGrants` collection in its scoped MongoDB database.
Campus resolves an active World Forge participant on each operation. The
module's keyed `WorldForge.Allows` delegate accepts that participant ID,
an action, optional world ID and cancellation token. It never resolves
identity or membership. Founding requires institution-wide Reader and Creator. Genesis edits require both Reader and Contributor covering the same world.

| Action | Assignment | Scope |
| --- | --- | --- |
| Browse | Reader | Any effective Reader assignment, with filtering before search |
| Read without a target | Reader | Institution |
| Read with a target | Reader | Institution or that world |
| Create | Creator | Institution only |
| Contribute | Contributor | Institution or that world |

An institution-wide grant includes future worlds. A targeted grant requires
the world's canonical lowercase N-format GUID. It never authorizes an
unfiltered list. Scope and role are independent. Preserve existing read
rights with separate Reader assignments. No grant implies stewardship,
GM appointment or campaign participation.

### Recording a reviewed decision

The Keycloak `/forge-admins` group is the root administrative authority.
Use the scoped WorldGrantAdministration service for interactive root
decisions. It checks the host's WorldForge.Administer policy on every
write and records the authenticated OIDC issuer and subject independently
of participation. Revoking a local grant cannot revoke this authority.
A root operator needs no local appointment or participant ID. The target
must still be a verified World Forge participant. The calling workflow
must resolve that target before submitting the decision.

The persistence methods for trusted participant-based imports remain
internal. No public HTTP, UI or MCP write endpoint is exposed.
Do not import assignments until reviewer bootstrap has been approved.

Keep a stable assignment GUID, participant, role, world (null means the
institution), issuer, reason, source reference and effective instant for
every approved decision. RecordAsync inserts once. Replaying the same
decision returns false even after revocation. Reusing an ID with changed
data fails. RevokeAsync records the first revoker, reason and UTC time
atomically. False means the ID was missing or already revoked. Investigate
a missing ID before replay. A new approval requires a new ID. Grants are
additive, so revoke every applicable assignment when removing a right.
The store rechecks effective time and revocation on each lookup.

For the MongoDB integration test, set WORLD_GRANTS_TEST_MONGO=1 with a
disposable standalone server on 127.0.0.1 port 37029. The test creates
and drops its own randomly named database.
