"use strict";

const field = document.getElementById("invite-code");
const status = document.getElementById("copy-status");

document.querySelector(".skip-link").addEventListener("click", event => {
  event.preventDefault();
  document.getElementById("main").focus();
});

function showInvite() {
  const match = /^#code=([ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{8})$/.exec(location.hash);
  field.value = match ? match[1] : "";
  status.textContent = "";
  document.getElementById("invalid-invite").hidden = Boolean(match);
  document.getElementById("invite").hidden = !match;
}

document.getElementById("copy-code").addEventListener("click", async () => {
  try {
    await navigator.clipboard.writeText(field.value);
    status.textContent = "Invite code copied.";
  } catch {
    field.focus();
    field.select();
    status.textContent = "Couldn’t copy automatically. Select and copy the code above.";
  }
});
window.addEventListener("hashchange", showInvite);
showInvite();
