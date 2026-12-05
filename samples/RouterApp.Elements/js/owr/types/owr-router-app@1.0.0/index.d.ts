/** A URL's parts, as react-router reports them. */
export interface Path {
  /** The path, starting with a slash. */
  pathname: string;
  /** The query, empty or starting with a question mark. */
  search: string;
  /** The fragment, empty or starting with a number sign. */
  hash: string;
}

/** Where the router is. */
export interface Location extends Path {
  /** The state the navigation carried, if any. */
  state: unknown;
  /** The entry's key. */
  key: string;
}

/** One route the current location matched. */
export interface RouteMatch {
  /** The URL parameters this route and its parents defined. */
  params: Record<string, string | undefined>;
  /** The part of the path this route matched. */
  pathname: string;
}

/** The navigation in progress. */
export interface RouterNavigation {
  /** `idle`, `loading` or `submitting`. */
  state: string;
  /** Where it is going, when one is in progress. */
  location?: Location;
}

/** What the router knows right now. */
export interface RouterState {
  /** The current location. */
  location: Location;
  /** False until the first loaders have finished. */
  initialized: boolean;
  /** The navigation in progress. */
  navigation: RouterNavigation;
  /** `POP`, `PUSH` or `REPLACE`: how the last navigation happened. */
  historyAction: string;
  /** The routes the location matched, outermost first. */
  matches: RouteMatch[];
}

/** Options for a navigation. */
export interface NavigateOptions {
  /** Replace the current history entry instead of adding one. */
  replace?: boolean;
  /** State to keep in the history entry. */
  state?: unknown;
}

/** The application's data router over the browser's history. */
export interface AppRouter {
  /** The router's state. */
  readonly state: RouterState;
  /** Navigates to a path (with search and fragment), runs the loaders and actions it needs, and resolves when it is done. */
  navigate(to: string, options?: NavigateOptions): Promise<void>;
  /** Moves through the history by a number of entries (negative goes back). */
  navigate(delta: number): Promise<void>;
  /** Calls `listener` after every state change. Returns the function that stops it. */
  subscribe(listener: (state: RouterState) => void): () => void;
}

/** The application's data router. */
export const router: AppRouter;
