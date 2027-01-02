export interface ArticleSummary {
  id: number;
  title: string;
  slug: string;
  summary: string;
  coverImageUrl: string | null;
  publishedAt: string;
  // When the content last changed; null when it never has.
  updatedAt: string | null;
}

export interface Article extends ArticleSummary {
  body: string;
}
