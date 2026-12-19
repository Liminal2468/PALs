const loginDialog = document.getElementById("loginDialog");
const loginTrigger = document.getElementById("loginTrigger");
const closeLoginDialog = document.getElementById("closeLoginDialog");
const loginChoices = document.getElementById("loginChoices");
const adminLoginForm = document.getElementById("adminLoginForm");
const adminEmail = document.getElementById("adminEmail");
const adminEmailStep = document.getElementById("adminEmailStep");
const adminCredentialStep = document.getElementById("adminCredentialStep");
const adminEmailContinue = document.getElementById("adminEmailContinue");
const adminCredentialSubmit = document.getElementById("adminCredentialSubmit");
const adminChangeEmail = document.getElementById("adminChangeEmail");
const adminPassword = document.getElementById("adminPassword");
const adminPasswordLabel = document.getElementById("adminPasswordLabel");
const adminMfaLabel = document.getElementById("adminMfaLabel");
const adminMfaCode = document.getElementById("adminMfaCode");
const adminMfaHint = document.getElementById("adminMfaHint");
const adminMfaSetup = document.getElementById("adminMfaSetup");
const adminMfaManualKey = document.getElementById("adminMfaManualKey");
const adminMfaQrCode = document.getElementById("adminMfaQrCode");
const adminOtpUriLink = document.getElementById("adminOtpUriLink");
const adminRecovery = document.getElementById("adminRecovery");
const adminRecoveryCodes = document.getElementById("adminRecoveryCodes");
const adminRecoveryContinue = document.getElementById("adminRecoveryContinue");
const allowedEmailDomains = ["@cubao.sti.edu.ph", "@pals.me"];
const developerMount = window.location.pathname.startsWith("/admin") ? "/admin" : "";
const developerRoute = path => `${developerMount}${path}`;
let mfaRequired = false;
let mfaSetup = false;
let recoveryComplete = false;
let credentialPrompt = "email";

function validateSchoolEmail(input, errorElement) {
    const email = input.value.trim();
    let error = "";

    if (
        email
        && !input.validity.typeMismatch
        && !allowedEmailDomains.some((domain) => email.toLowerCase().endsWith(domain))
    ) {
        error = "Use an authorized @cubao.sti.edu.ph or @pals.me account.";
    } else if (email && input.validity.typeMismatch) {
        error = "Enter a valid email address.";
    }

    input.setCustomValidity(error);
    errorElement.textContent = error;
    return !error && input.validity.valid;
}

function setLoginView(view) {
    loginChoices.hidden = view !== "choices";
    adminLoginForm.hidden = view !== "admin";
    if (view === "admin") {
        if (credentialPrompt === "totp") adminMfaCode.focus();
        else if (credentialPrompt === "password") adminPassword.focus();
        else adminEmail.focus();
    }
}

function setMfaRequired(required) {
    mfaRequired = required;
    updateCredentialFields();
    if (required) adminMfaCode.focus();
}

function updateCredentialFields() {
    const hasCredentialPrompt = credentialPrompt !== "email";
    const needsCode = hasCredentialPrompt
        && !recoveryComplete
        && (mfaRequired || mfaSetup || credentialPrompt === "totp");
    adminEmailStep.hidden = hasCredentialPrompt;
    adminCredentialStep.hidden = !hasCredentialPrompt;
    adminPassword.hidden = !hasCredentialPrompt || needsCode || recoveryComplete;
    adminPasswordLabel.hidden = !hasCredentialPrompt || needsCode || recoveryComplete;
    adminPassword.required = hasCredentialPrompt && !needsCode && !recoveryComplete;
    adminMfaLabel.hidden = !needsCode;
    adminMfaCode.hidden = !needsCode;
    adminMfaCode.required = needsCode;
    adminMfaHint.hidden = !needsCode;
}

function setMfaStage(stage) {
    mfaSetup = stage === "setup";
    recoveryComplete = stage === "recovery";
    if (stage === "password") credentialPrompt = "email";
    const needsCode = stage === "verify" || mfaSetup;
    if (needsCode || recoveryComplete) credentialPrompt = "totp";
    setMfaRequired(needsCode);
    updateCredentialFields();
    adminMfaSetup.hidden = !mfaSetup;
    adminRecovery.hidden = !recoveryComplete;
    if (!mfaSetup) {
        adminMfaQrCode.hidden = true;
        adminMfaQrCode.removeAttribute("src");
        adminOtpUriLink.hidden = true;
        adminOtpUriLink.removeAttribute("href");
        adminMfaManualKey.textContent = "";
    }
    adminCredentialSubmit.hidden = recoveryComplete;
    updateSubmitState();
    if (recoveryComplete) adminRecoveryContinue.focus();
}

loginTrigger.addEventListener("click", () => {
    setMfaStage("password");
    adminMfaCode.value = "";
    setLoginView("choices");
    loginDialog.showModal();
});
closeLoginDialog.addEventListener("click", () => loginDialog.close());
document.getElementById("adminLoginChoice").addEventListener("click", () => {
    setMfaStage("password");
    adminMfaCode.value = "";
    setLoginView("admin");
});
document.querySelectorAll(".login-back:not(#adminChangeEmail)").forEach((button) => {
    button.addEventListener("click", () => {
        setMfaStage("password");
        adminMfaCode.value = "";
        adminPassword.value = "";
        setLoginView("choices");
    });
});
adminChangeEmail.addEventListener("click", () => {
    setMfaStage("password");
    adminMfaCode.value = "";
    adminPassword.value = "";
    updateSubmitState();
    adminEmail.focus();
});

function updateSubmitState(clearStatus = true) {
    const emailValid = validateSchoolEmail(adminEmail, document.getElementById("adminEmailError"));
    updateCredentialFields();
    const needsCode = credentialPrompt === "totp" || mfaRequired || mfaSetup;
    const secondFactorReady = !needsCode || adminMfaCode.value.replaceAll(" ", "").length >= 6;
    adminEmailContinue.disabled = !adminEmail.value.trim() || !emailValid;
    adminCredentialSubmit.disabled =
        recoveryComplete
        || credentialPrompt === "email"
        || !adminEmail.value.trim()
        || !emailValid
        || (!needsCode && !adminPassword.value)
        || !secondFactorReady;
    if (clearStatus) document.getElementById("adminLoginStatus").textContent = "";
}

adminEmail.addEventListener("input", updateSubmitState);
adminPassword.addEventListener("input", updateSubmitState);
adminMfaCode.addEventListener("input", updateSubmitState);

adminLoginForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    if (recoveryComplete) return;
    if (!validateSchoolEmail(adminEmail, document.getElementById("adminEmailError"))) {
        adminEmail.reportValidity();
        return;
    }
    if (credentialPrompt === "email") {
        credentialPrompt = "password";
        adminMfaCode.value = "";
        adminPassword.value = "";
        updateSubmitState();
        adminPassword.focus();
        return;
    }
    if (!mfaRequired && !mfaSetup && credentialPrompt !== "totp" && !adminPassword.value) {
        adminPassword.reportValidity();
        return;
    }
    if ((mfaRequired || mfaSetup || credentialPrompt === "totp")
        && adminMfaCode.value.replaceAll(" ", "").length < 6) {
        adminMfaCode.reportValidity();
        return;
    }

    const status = document.getElementById("adminLoginStatus");
    const submit = adminCredentialSubmit;
    submit.disabled = true;
    status.textContent = mfaSetup
        ? "Confirming authenticator setup…"
        : "Signing in…";
    try {
        const endpoint = mfaSetup
            ? "/dev/mfa/confirm"
            : mfaRequired
                ? "/dev/mfa/verify"
                : "/dev/login";
        const response = await fetch(developerRoute(endpoint), {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: mfaSetup || mfaRequired
                ? JSON.stringify({ code: adminMfaCode.value })
                : JSON.stringify({ email: adminEmail.value.trim(), password: adminPassword.value }),
        });
        const result = await response.json().catch(() => ({}));
        if (!response.ok) {
            status.textContent = response.status === 429
                ? "Too many developer sign-in attempts. Wait a few minutes before trying again."
                : result.error?.message ?? "Developer sign-in failed.";
            if (mfaRequired) {
                adminMfaCode.value = "";
                adminMfaCode.focus();
            }
            submit.disabled = false;
            return;
        }
        if (result.data?.status === "mfa_setup_required") {
            adminPassword.value = "";
            await beginMfaSetup(status);
            return;
        }
        if (result.data?.status === "mfa_required") {
            setMfaStage("verify");
            adminPassword.value = "";
            status.textContent = "Enter the current code from your authenticator app.";
            updateSubmitState();
            return;
        }
        if (mfaSetup && Array.isArray(result.data?.recoveryCodes)) {
            adminRecoveryCodes.textContent = result.data.recoveryCodes.join("\n");
            setMfaStage("recovery");
            status.textContent = "Authenticator setup is complete.";
            return;
        }
        sessionStorage.setItem("pals.developer.email", result.data.email);
        window.location.assign(developerRoute("/pals.html"));
    } catch {
        status.textContent = "The developer authentication service is unavailable or setup failed.";
        submit.disabled = false;
    } finally {
        if (!mfaRequired) adminPassword.value = "";
        updateSubmitState(false);
    }
});

adminRecoveryContinue.addEventListener("click", () => {
    sessionStorage.setItem("pals.developer.email", adminEmail.value.trim());
    window.location.assign(developerRoute("/pals.html"));
});

async function beginMfaSetup(status) {
    const setupResponse = await fetch(developerRoute("/dev/mfa/setup"), { method: "POST" });
    const setup = await setupResponse.json().catch(() => ({}));
    if (
        !setupResponse.ok
        || typeof setup.data?.manualKey !== "string"
        || typeof setup.data?.qrCodeDataUri !== "string"
        || !setup.data.qrCodeDataUri.startsWith("data:image/svg+xml;base64,")
    ) {
        throw new Error(setup.error?.message ?? "Authenticator setup could not be started.");
    }
    if (typeof setup.data.account === "string") adminEmail.value = setup.data.account;
    adminMfaManualKey.textContent = setup.data.manualKey;
    adminMfaQrCode.src = setup.data.qrCodeDataUri;
    adminMfaQrCode.hidden = false;
    if (typeof setup.data.otpauthUri === "string" && setup.data.otpauthUri.startsWith("otpauth://totp/")) {
        adminOtpUriLink.href = setup.data.otpauthUri;
        adminOtpUriLink.hidden = false;
    }
    setMfaStage("setup");
    setLoginView("admin");
    if (!loginDialog.open) loginDialog.showModal();
    updateSubmitState();
    status.textContent = "Scan the QR code, then enter the current authenticator code to finish setup.";
}

async function resumeMfaSetup() {
    const response = await fetch(developerRoute("/dev/mfa"), { cache: "no-store" });
    if (!response.ok) return;
    const result = await response.json().catch(() => ({}));
    if (result.data?.setupRequired !== true || typeof result.data.email !== "string") return;
    adminEmail.value = result.data.email;
    if (result.data.enabled === true) {
        const logoutResponse = await fetch(developerRoute("/dev/logout"), { method: "POST" });
        const logout = await logoutResponse.json().catch(() => ({}));
        if (!logoutResponse.ok) {
            throw new Error(logout.error?.message ?? "The pending setup session could not be cleared. Reload and try again.");
        }

        setMfaStage("password");
        credentialPrompt = "password";
        adminPassword.value = "";
        adminMfaCode.value = "";
        updateSubmitState(false);
        setLoginView("admin");
        if (!loginDialog.open) loginDialog.showModal();
        document.getElementById("adminLoginStatus").textContent =
            "An authenticator is already enabled. Sign in again to verify it.";
        return;
    }
    await beginMfaSetup(document.getElementById("adminLoginStatus"));
}

resumeMfaSetup().catch(error => {
    document.getElementById("adminLoginStatus").textContent =
        error.message || "Authenticator setup could not be resumed. Reload /admin/ and try again.";
});

loginDialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    loginDialog.close();
});
loginDialog.addEventListener("click", (event) => {
    if (event.target === loginDialog) loginDialog.close();
});
