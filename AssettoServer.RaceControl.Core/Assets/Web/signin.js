const form = document.querySelector("form");
const key = document.getElementById("key");
const submit = form.querySelector("button");
const error = form.querySelector("[role=alert]");

form.addEventListener("submit", async event => {
  event.preventDefault();
  submit.disabled = true;
  error.textContent = "";
  try {
    const response = await fetch("/admin/auth/admin", {
      method: "POST",
      headers: { "X-ASRC-Admin": key.value.trim() },
    });
    if (response.ok) {
      location.replace("/admin");
      return;
    }
    error.textContent = response.status === 429
      ? "Too many attempts. Try again in a minute." : "Check your admin key and try again.";
  } catch {
    error.textContent = "Could not reach Race Control.";
  } finally {
    key.value = "";
    submit.disabled = false;
  }
});
