/** The search that finds a person's photos: by name when they have one, otherwise by id. */
export function personQuery(person: { id: string; name: string | null }) {
  if (!person.name) return `person:${person.id}`;
  return /\s/.test(person.name) ? `person:"${person.name}"` : `person:${person.name}`;
}
