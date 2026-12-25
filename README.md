# World Forge

*Where worlds take on a life of their own.*

The World Forge is an institution of the Aetheric Forge for collaborative creation, exploration and evolution of persistent fictional worlds capable of enduring independently of their founders. A world is the primary organising entity. Games, campaigns, stories, geography, lore, inhabitants and other creative endeavours belong within worlds, not the reverse.

## Institutional bootstrap

The initial release provides an authenticated world catalogue, founding workflow and world detail view. Every world has an independent identifier, founding premise and authenticated founder provenance; it begins in Genesis. Incubation, Emergence and Continuity are named lifecycle phases, not yet transitions or governance mechanisms. Foundership is attribution, not perpetual authority. The initial catalogue is shared with authenticated Campus members. Genesis supports collaborative editing through Campus participation and the contributor policy. See [Genesis workspace](GENESIS.md) for the creative workflow, storage and verification. Stewardship, canon resolution, contributions, simulation and the Game Room are subsequent design work.

World Forge owns its world registry in an institution-scoped MongoDB knowledge resource, using the provisioner's existing MongoDB resource model. Library remains the canonical knowledge institution; World Forge does not copy or modify Library records. No campaign is required to found a world.

## Build

    git submodule update --init --recursive
    dotnet test tests/WorldForge.Tests --configuration Release
    dotnet publish WorldForge.Web --configuration Release

The Razor module exposes the standard institution plugin package and authenticated routes under /world-forge. It is independently pinned in the Campus module registry, with institution and binding documents under institution/.

Campus enables the module using WorldForge__Enabled=true when scoped MongoDB configuration is available. WorldForge__MongoDb__Host, Port, DatabaseName, Username, Password and AuthenticationDatabase are institution-owned settings (use the existing provisioning process; do not commit credentials). The binding provisions the forge-worlds database. The initial admin catalogue entry provisions that resource; installation-specific consumer delivery and host activation are a separate operational step.
