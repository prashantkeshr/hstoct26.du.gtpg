// The website keeps only the username. The password goes to the browser's own password
// manager, which stores it encrypted and asks before saving.
const KEY = 'dh_username'

export const rememberedUser = () => localStorage.getItem(KEY) ?? ''

export async function remember(username: string, password: string, wanted: boolean): Promise<void> {
  if (!wanted) {
    localStorage.removeItem(KEY)
    return
  }
  localStorage.setItem(KEY, username)
  const Credential = (window as { PasswordCredential?: new (data: { id: string; password: string }) => Credential }).PasswordCredential
  // Other browsers offer to save from the sign-in form itself
  if (Credential) await navigator.credentials.store(new Credential({ id: username, password })).catch(() => {})
}
