import { redirectMissingPath } from "@/features/seo/server";

export const unstable_paramMatching = { legacy: "blocking" };
export const instant = false;

export default async function LegacyPage({ params, searchParams }: PageProps<"/[...legacy]">) {
  const { legacy } = await params;
  const path = "/" + legacy.map(encodeURIComponent).join("/");
  const query = new URLSearchParams();
  for (const [key, value] of Object.entries(await searchParams)) {
    if (typeof value === "string") query.append(key, value);
    else for (const item of value ?? []) query.append(key, item);
  }
  return redirectMissingPath(path, query);
}
