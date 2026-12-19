/** Pictures uploaded to search with, by their like: token, to show beside the search box until the page is closed. */
const pictures = new Map<string, string>();

export function rememberPicture(token: string, picture: Blob) {
  pictures.set(token, URL.createObjectURL(picture));
}

export const pictureUrl = (token: string) => pictures.get(token);
