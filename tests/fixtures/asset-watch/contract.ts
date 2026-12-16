export interface Updates {
    /** Return the current Asset. */
    grant(): Promise<string>;
    /** Record the Asset change. */
    listen(event: {name: string; url: string; source: string; reason: string; sender: string; size?: number; assets: {asset: string}}): Promise<void>;
}
