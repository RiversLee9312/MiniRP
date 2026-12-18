export interface Updates {
    /** The current Asset changed. */
    readonly currentChanged: HookField<AssetChangedEvent>;
    /** Return the current Asset. */
    grant(): Promise<AssetURL>;
    /** Record the Asset change. */
    listen(event: {name: string; url: AssetURL; source: HookURL; reason: string; sender: string; size?: number; assets: {asset: AssetURL}}): Promise<void>;
}
