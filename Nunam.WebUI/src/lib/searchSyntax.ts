/** Filter keys the server reads from the search box (Nunam.API/Services/SearchQuery). */
export const filterKeys = ['path', 'name', 'rating', 'safety', 'type', 'ext', 'machine', 'described', 'by', 'modified', 'size', 'person', 'face', 'like'];

export interface TypedFilter {
  key: string;
  value: string;
  negated: boolean;
  /** As typed, so it can be taken back out of the query. */
  raw: string;
}

const filterToken = /^(-)?([A-Za-z]+):(.+)$/;

function tokenize(query: string): string[] {
  const tokens: string[] = [];
  let current = '';
  let quoted = false;
  for (const c of query) {
    if (c === '"') quoted = !quoted;
    if (/\s/.test(c) && !quoted) {
      if (current) tokens.push(current);
      current = '';
    } else {
      current += c;
    }
  }
  if (current) tokens.push(current);
  return tokens;
}

/** Splits the search box into its filters and the words left to search for, the way the server does. */
export function parseQuery(query: string): { text: string; filters: TypedFilter[] } {
  const text: string[] = [];
  const filters: TypedFilter[] = [];
  for (const token of tokenize(query)) {
    const match = filterToken.exec(token);
    if (match && filterKeys.includes(match[2].toLowerCase())) {
      let value = match[3];
      if (value.length >= 2 && value.startsWith('"') && value.endsWith('"')) value = value.slice(1, -1);
      const key = match[2].toLowerCase();
      filters.push({ key: key === 'safety' ? 'rating' : key, value, negated: match[1] === '-', raw: token });
    } else {
      text.push(token);
    }
  }
  return { text: text.join(' '), filters };
}

/** The query without one filter, as typed. */
export function removeFilter(query: string, filter: TypedFilter): string {
  return tokenize(query).filter((t) => t !== filter.raw).join(' ');
}
