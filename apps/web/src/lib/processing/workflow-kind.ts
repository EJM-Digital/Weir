import type { MediaManagerConnection } from "../media-managers/media-managers-api";
import { connectionTitle } from "../ui/connection-title";
import type { ProcessingLibrary } from "./libraries-api";

/**
 * Every workflow is one of two kinds, and every page says so in the same words: Weir only (Weir watches a
 * folder and writes cleaned files to an output folder, and nothing else is involved), or linked to a media
 * manager (it hands files over or imports the result, and Weir reports back). Both can exist at once.
 * A bare download client only suggests a watched folder, so it never makes a workflow linked.
 */
export type WorkflowManager = {
  id: number;
  name: string;
  kind: string | null;
};

export type WorkflowKind =
  { kind: "weir_only" } | { kind: "linked"; managers: WorkflowManager[] };

const REMOVED_MANAGER = "a removed media manager";

/** The one rule that tells the two kinds apart: a workflow is Weir only when no media manager is linked to it. */
export function workflowKindName(
  workflow: Pick<ProcessingLibrary, "manager_connection_ids">,
): WorkflowKind["kind"] {
  return workflow.manager_connection_ids.length === 0 ? "weir_only" : "linked";
}

export function workflowKindOf(
  workflow: Pick<ProcessingLibrary, "manager_connection_ids">,
  connections: MediaManagerConnection[],
): WorkflowKind {
  if (workflowKindName(workflow) === "weir_only") {
    return { kind: "weir_only" };
  }
  return {
    kind: "linked",
    managers: workflow.manager_connection_ids.map((id) => {
      const connection = connections.find((c) => c.id === id);
      return {
        id,
        name: connection ? connectionTitle(connection) : REMOVED_MANAGER,
        kind: connection?.kind ?? null,
      };
    }),
  };
}

/**
 * Whether the workflow has anything to work on: a folder of its own, or a media manager whose library it cleans in
 * place. A new Weir starts with workflows that have neither, which do nothing until they are given folders.
 */
export function isSetUp(
  workflow: Pick<
    ProcessingLibrary,
    "watched_folder" | "output_folder" | "manager_connection_ids"
  >,
): boolean {
  return (
    workflow.watched_folder.trim() !== "" ||
    workflow.output_folder.trim() !== "" ||
    workflow.manager_connection_ids.length > 0
  );
}

export const WEIR_ONLY_LABEL = "Weir only";

/** "A", "A and B", "A, B and C". */
export function joinNames(names: string[]): string {
  if (names.length <= 1) return names.join("");
  return `${names.slice(0, -1).join(", ")} and ${names[names.length - 1]}`;
}

/** The badge: "Weir only" or "Linked to Deluno". */
export function workflowBadgeLabel(kind: WorkflowKind): string {
  return kind.kind === "weir_only"
    ? WEIR_ONLY_LABEL
    : `Linked to ${joinNames(kind.managers.map((m) => m.name))}`;
}

function handOff(manager: WorkflowManager): string {
  switch (manager.kind) {
    case "deluno":
      return `${manager.name} hands each finished download to Weir, then imports the cleaned file.`;
    case "sonarr":
    case "radarr":
      return `Weir watches the folder ${manager.name} downloads to, and ${manager.name} imports the cleaned files.`;
    default:
      return `${manager.name} sends files to Weir and hears back when they are cleaned.`;
  }
}

/** One sentence on how files arrive and where they go, for the row or heading under the badge. */
export function workflowKindNote(kind: WorkflowKind): string {
  return kind.kind === "weir_only"
    ? "Files that appear in the watched folder are cleaned into the output folder. Nothing else is involved."
    : kind.managers.map(handOff).join(" ");
}

/** How many workflows of each kind, for a line above a list: "2 linked, 1 Weir only". */
export function workflowKindCounts(kinds: WorkflowKind[]): string {
  const linked = kinds.filter((kind) => kind.kind === "linked").length;
  const weirOnly = kinds.length - linked;
  return [
    linked > 0 ? `${linked} linked to a media manager` : null,
    weirOnly > 0 ? `${weirOnly} ${WEIR_ONLY_LABEL}` : null,
  ]
    .filter((part): part is string => part !== null)
    .join(" · ");
}

/** A linked workflow never removes or moves the original: the download client and the media manager own it. Undefined when Weir only. */
export function originalStaysReason(kind: WorkflowKind): string | undefined {
  return kind.kind === "linked"
    ? `Linked to ${joinNames(kind.managers.map((m) => m.name))}: the original stays with your download client, which may still be seeding.`
    : undefined;
}

/** The linked managers that hand this workflow its downloads (Deluno). Weir's own scan never feeds such a workflow. */
export function handedOffBy(kind: WorkflowKind): WorkflowManager[] {
  return kind.kind === "linked"
    ? kind.managers.filter((manager) => manager.kind === "deluno")
    : [];
}

/** Why there is nothing to scan: "Deluno hands this workflow its downloads." Null when Weir's own scan feeds it. */
export function handedOffNote(kind: WorkflowKind): string | null {
  const managers = handedOffBy(kind);
  return managers.length === 0
    ? null
    : `${joinNames(managers.map((manager) => manager.name))} hands this workflow its downloads.`;
}
