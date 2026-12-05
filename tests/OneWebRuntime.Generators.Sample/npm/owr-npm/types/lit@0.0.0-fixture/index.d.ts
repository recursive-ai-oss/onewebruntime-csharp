/** A reactive custom element base class, reduced to the members the proxy generator reads. */
export declare class ReactiveElement extends HTMLElement {
    /** True while an update is scheduled. */
    readonly isUpdatePending: boolean;
    /** True once the element has rendered at least once. */
    readonly hasUpdated: boolean;
    /** Resolves when the element has finished updating. */
    get updateComplete(): Promise<boolean>;
    /** Requests an update of the element. */
    requestUpdate(name?: PropertyKey, oldValue?: unknown): void;
    connectedCallback(): void;
    disconnectedCallback(): void;
    protected performUpdate(): void | Promise<unknown>;
    protected willUpdate(changedProperties: Map<PropertyKey, unknown>): void;
    static styles?: unknown;
}
export declare class LitElement extends ReactiveElement {
    protected render(): unknown;
}
export declare const html: (strings: TemplateStringsArray, ...values: unknown[]) => unknown;
