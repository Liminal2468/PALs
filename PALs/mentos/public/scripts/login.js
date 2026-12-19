// LOG1: Load the login components and initialize dialog state.
async function initializeLogin() {
    const componentVersion = "password-reset-flow-v1";
    const [loginComponent, verifyComponent] = await Promise.all([
        fetch(`/components/login/modal.login.htm?v=${componentVersion}`, { cache: "no-store" }).then(response => response.ok ? response.text() : Promise.reject(new Error("Login component unavailable."))),
        fetch(`/components/login/modal.verify.html?v=${componentVersion}`, { cache: "no-store" }).then(response => response.ok ? response.text() : Promise.reject(new Error("Verification component unavailable.")))
    ]);
    document.getElementById("loginComponent").innerHTML = loginComponent;
    document.getElementById("verifyComponent").innerHTML = verifyComponent;

const loginDialog = document.getElementById("loginDialog");
const loginDialogTitle = document.getElementById("loginDialogTitle");
const loginDialogDescription = document.getElementById("loginDialogDescription");
const loginTrigger = document.getElementById("loginTrigger");
const closeLoginDialog = document.getElementById("closeLoginDialog");
const loginChoices = document.getElementById("loginChoices");
const userLoginForm = document.getElementById("userLoginForm");
const studentPasswordLoginForm = document.getElementById("studentPasswordLoginForm");
const adminLoginForm = document.getElementById("adminLoginForm");
const userEmail = document.getElementById("userEmail");
const acceptTerms = document.getElementById("acceptTerms");
const userLoginSubmit = userLoginForm.querySelector(".login-submit");
const studentPasswordEmail = document.getElementById("studentPasswordEmail");
const studentPassword = document.getElementById("studentPassword");
const studentPasswordSubmit = document.getElementById("studentPasswordSubmit");
const forgotStudentPassword = document.getElementById("forgotStudentPassword");
const passwordResetRequestStatus = document.getElementById("passwordResetRequestStatus");
const passwordResetSentDialog = document.getElementById("passwordResetSentDialog");
const termsDialog = document.getElementById("termsDialog");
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
const verifyDialog = document.getElementById("verifyDialog");
const verifyForm = document.getElementById("verifyForm");
const verifyCode = document.getElementById("verifyCode");
const verifyResend = document.getElementById("verifyResend");
const verifyResendStatus = document.getElementById("verifyResendStatus");
const passwordSetupDialog = document.getElementById("passwordSetupDialog");
const passwordSetupForm = document.getElementById("passwordSetupForm");
const schoolEmailDomain = "@cubao.sti.edu.ph";
const developerEmailDomain = "@pals.me";
bindSchoolEmailSuggestion(
    userEmail,
    document.getElementById("userEmailDomainSuggestion"),
    document.querySelector("#userEmailDomainSuggestion button")
);
bindSchoolEmailSuggestion(
    studentPasswordEmail,
    document.getElementById("studentPasswordEmailDomainSuggestion"),
    document.querySelector("#studentPasswordEmailDomainSuggestion button")
);
let adminCredentialStage = "email";
let verificationCodeLength = 6;
let resendTimer = null;
let verificationEmail = "";
let passwordResetEmail = "";
const isDummyEmail = value => /^dummy\.[0-9]{6}@cubao\.sti\.edu\.ph$/i.test(value.trim());
const isAdminLoginAddress = value => value.trim().toLowerCase().endsWith(developerEmailDomain);
const requiresStudentTerms = value => !isDummyEmail(value) && !isAdminLoginAddress(value);

// LOG2: Validate email addresses and determine student/admin login eligibility.
function updateUserLoginAvailability(valid = validateSchoolEmail(userEmail, document.getElementById("userEmailError"))) {
    const termsRequired = requiresStudentTerms(userEmail.value);
    acceptTerms.required = termsRequired;
    userLoginSubmit.disabled = !userEmail.value.trim() || !valid || (termsRequired && !acceptTerms.checked);
}

function setVerificationCodeLength(length) {
    verificationCodeLength = length;
    verifyCode.pattern = `[0-9]{${length}}`;
    verifyCode.minLength = length;
    verifyCode.maxLength = length;
    verifyCode.placeholder = `Enter your ${length}-digit code here`;
    document.getElementById("verifyDialogDescription").textContent =
        `Enter the ${length}-digit code sent to your school email.`;
}

function validateSchoolEmail(input, errorElement) {
    const email = input.value.trim();
    let error = "";

    const normalizedEmail = email.toLowerCase();
    if (
        email
        && !input.validity.typeMismatch
        && !normalizedEmail.endsWith(schoolEmailDomain)
        && !normalizedEmail.endsWith(developerEmailDomain)
    ) {
        error = "Use your school email or authorized @pals.me address.";
    } else if (email && input.validity.typeMismatch) {
        error = "Enter a valid email address.";
    }

    input.setCustomValidity(error);
    errorElement.textContent = error;
    return !error && input.validity.valid;
}

function bindSchoolEmailSuggestion(input, suggestion, button) {
    const updateSuggestion = () => {
        const value = input.value.trim();
        const atIndex = value.lastIndexOf("@");
        const normalizedValue = value.toLowerCase();
        suggestion.hidden = atIndex <= 0
            || normalizedValue.endsWith(schoolEmailDomain)
            || normalizedValue.endsWith(developerEmailDomain);
    };

    input.addEventListener("input", updateSuggestion);
    button.addEventListener("click", () => {
        const value = input.value.trim();
        const atIndex = value.lastIndexOf("@");
        if (atIndex <= 0) return;
        input.value = `${value.slice(0, atIndex)}${schoolEmailDomain}`;
        input.dispatchEvent(new Event("input", { bubbles: true }));
        input.focus();
        input.setSelectionRange(input.value.length, input.value.length);
    });
    updateSuggestion();
}

function validateAdminEmail(input, errorElement) {
    input.setCustomValidity("");
    const email = input.value.trim().toLowerCase();
    const validFormat = input.validity.valid;
    const validDomain = email.endsWith("@cubao.sti.edu.ph") || email.endsWith("@pals.me");
    const error = !email
        ? ""
        : !validFormat
            ? "Enter a valid email address."
            : !validDomain
                ? "Use an authorized PALs administrator email."
                : "";
    input.setCustomValidity(error);
    errorElement.textContent = error;
    return Boolean(email) && validFormat && validDomain;
}

// LOG3: Switch between the available login panels.
function setLoginView(view) {
    const showChoices = view === "choices";
    const showAdmin = view === "admin";
    loginChoices.hidden = !showChoices;
    userLoginForm.hidden = view !== "user";
    studentPasswordLoginForm.hidden = view !== "studentPassword";
    adminLoginForm.hidden = view !== "admin";
    loginDialogTitle.textContent = showAdmin ? "Administrator sign-in" : "Sign in to PALs";
    loginDialogDescription.textContent = showAdmin
        ? "Use an authorized administrator or developer account."
        : "Use your STI College Cubao school account.";

    if (view === "user") {
        const valid = validateSchoolEmail(userEmail, document.getElementById("userEmailError"));
        updateUserLoginAvailability(valid);
        userEmail.focus();
    }
    if (view === "studentPassword") {
        studentPasswordEmail.value = userEmail.value.trim();
        studentPassword.focus();
    }
    if (showAdmin) {
        adminEmail.focus();
    }
}

// LOG4: Request and manage student email/PIN verification attempts.
function startResendCountdown() {
    // Disabled timer as for suggestion
    // if (resendTimer) clearInterval(resendTimer);
    // let remaining = 30;
    // verifyResend.disabled = true;
    // verifyResend.textContent = `Resend code in ${remaining} seconds`;
    // resendTimer = setInterval(() => {
    //     remaining -= 1;
    //     if (remaining <= 0) {
    //         clearInterval(resendTimer);
    //         resendTimer = null;
    //         verifyResend.disabled = false;
    //         verifyResend.textContent = "Resend code";
    //         return;
    //     }
    //     verifyResend.textContent = `Resend code in ${remaining} ${remaining === 1 ? "second" : "seconds"}`;
    // }, 1000);
    verifyResend.disabled = false;
    verifyResend.textContent = "Resend code";
    verifyResendStatus.textContent = "Code has been sent, valid for 60s";
}

function stopResendCountdown() {
    if (resendTimer) clearInterval(resendTimer);
    resendTimer = null;
    verifyResend.disabled = true;
}

async function requestVerificationCode(email) {
    const dummy = isDummyEmail(email);
    if (isAdminLoginAddress(email)) return "admin";
    const response = await fetch("/api/v1/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        credentials: "same-origin",
        body: JSON.stringify({ email, termsAccepted: acceptTerms.checked || dummy })
    });
    const body = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(body?.error?.message || "Sign-in failed.");
    if (body.authenticated === true && body.dummy === true) return null;
    if (body.adminLoginRequired === true) return "admin";
    if (body.passwordRequired) return true;
    configureVerificationAttempt(body, email);
    return false;
}

function configureVerificationAttempt(body, email) {
    if (!body.verificationRequired) throw new Error("The authentication service did not start a verification attempt.");
    if (!Number.isInteger(body.codeLength) || body.codeLength !== 6) {
        throw new Error("The authentication service returned an invalid verification code length.");
    }
    verificationEmail = email;
    setVerificationCodeLength(body.codeLength);
    startResendCountdown();
}

function showVerificationDialog() {
    loginDialog.close();
    verifyCode.value = "";
    document.getElementById("verifyCodeError").textContent = "";
    document.getElementById("verifyStatus").textContent = "";
    verifyDialog.showModal();
    verifyCode.focus();
}

// LOG5: Show the administrator email, password, or authenticator-code step.
function setAdminCredentialStage(stage) {
    adminCredentialStage = stage;
    const showEmail = stage === "email";
    const showPassword = stage === "password";
    const showTotp = stage === "totp";
    adminEmailStep.hidden = !showEmail;
    adminCredentialStep.hidden = showEmail;
    adminPassword.hidden = !showPassword;
    adminPasswordLabel.hidden = !showPassword;
    adminPassword.required = showPassword;
    adminMfaLabel.hidden = !showTotp;
    adminMfaCode.hidden = !showTotp;
    adminMfaCode.required = showTotp;
    adminMfaHint.hidden = !showTotp;
    if (showEmail) adminEmail.focus();
    if (showPassword) adminPassword.focus();
    if (showTotp) adminMfaCode.focus();
    updateAdminSubmitState();
}

function updateAdminSubmitState() {
    const emailValid = validateAdminEmail(adminEmail, document.getElementById("adminEmailError"));
    adminEmailContinue.disabled = !adminEmail.value.trim() || !emailValid;
    const credentialReady = adminCredentialStage === "password"
        ? Boolean(adminPassword.value)
        : adminCredentialStage === "totp"
            ? adminMfaCode.value.replaceAll(" ", "").length >= 6
            : false;
    adminCredentialSubmit.disabled = !emailValid || !credentialReady;
}

// LOG6: Bind login entry points and route users into the appropriate flow.
function openLoginChoices() {
    setLoginView("choices");
    loginDialog.showModal();
}

loginTrigger.addEventListener("click", openLoginChoices);
document.querySelector("[data-login-aware]")?.addEventListener("click", async event => {
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();

    const link = event.currentTarget;
    if (link.dataset.checkingSession === "true") return;
    link.dataset.checkingSession = "true";
    link.setAttribute("aria-busy", "true");
    try {
        const response = await fetch("/api/v1/session", {
            credentials: "same-origin",
            cache: "no-store"
        });
        const contentType = response.headers.get("content-type") || "";
        if (response.status === 401 || !contentType.includes("application/json")) {
            openLoginChoices();
            return;
        }
        if (!response.ok) throw new Error(`Session check failed (${response.status}).`);
        window.location.assign(link.href);
    } catch (error) {
        console.error("Unable to verify the PALs session before navigation:", error);
        window.location.assign(link.href);
    } finally {
        delete link.dataset.checkingSession;
        link.removeAttribute("aria-busy");
    }
});
closeLoginDialog.addEventListener("click", () => loginDialog.close());
document.getElementById("openTerms").addEventListener("click", (event) => {
    event.preventDefault();
    termsDialog.showModal();
});
document.getElementById("closeTerms").addEventListener("click", () => termsDialog.close());
document.getElementById("closeTermsConfirm").addEventListener("click", () => termsDialog.close());
termsDialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    termsDialog.close();
});

document.getElementById("userLoginChoice").addEventListener("click", () => setLoginView("user"));
document.getElementById("adminLoginChoice").addEventListener("click", () => {
    setAdminCredentialStage("email");
    setLoginView("admin");
});
document.querySelectorAll(".login-back:not(#adminChangeEmail)").forEach((button) => {
    button.addEventListener("click", () => {
        setAdminCredentialStage("email");
        adminMfaCode.value = "";
        adminPassword.value = "";
        setLoginView("choices");
    });
});
adminChangeEmail.addEventListener("click", () => {
    adminPassword.value = "";
    adminMfaCode.value = "";
    setAdminCredentialStage("email");
});

userEmail.addEventListener("input", () => {
    const valid = validateSchoolEmail(userEmail, document.getElementById("userEmailError"));
    updateUserLoginAvailability(valid);
    document.getElementById("userLoginStatus").textContent = "";
});

acceptTerms.addEventListener("change", () => {
    const valid = validateSchoolEmail(userEmail, document.getElementById("userEmailError"));
    updateUserLoginAvailability(valid);
    document.getElementById("userLoginStatus").textContent = "";
});

adminEmail.addEventListener("input", () => {
    updateAdminSubmitState();
    document.getElementById("adminLoginStatus").textContent = "";
});

adminPassword.addEventListener("input", () => {
    updateAdminSubmitState();
    document.getElementById("adminLoginStatus").textContent = "";
});

adminMfaCode.addEventListener("input", () => {
    updateAdminSubmitState();
    document.getElementById("adminLoginStatus").textContent = "";
});

userLoginForm.addEventListener("submit", (event) => {
    event.preventDefault();
    const userLoginStatus = document.getElementById("userLoginStatus");
    const email = userEmail.value.trim();
    const termsRequired = requiresStudentTerms(email);
    if (!validateSchoolEmail(userEmail, document.getElementById("userEmailError")) || (!acceptTerms.checked && termsRequired)) {
        if (!acceptTerms.checked && termsRequired) acceptTerms.reportValidity();
        userEmail.reportValidity();
        return;
    }

    userLoginSubmit.disabled = true;
    requestVerificationCode(email).then(passwordRequired => {
        if (passwordRequired === null) {
            window.location.assign("/pals");
            return;
        }
        if (passwordRequired === "admin") {
            adminEmail.value = email;
            adminPassword.value = "";
            adminMfaCode.value = "";
            setLoginView("admin");
            setAdminCredentialStage("password");
            document.getElementById("adminLoginStatus").textContent =
                "This account uses administrator sign-in. Enter its password, then set up or verify Google Authenticator.";
            return;
        }
        if (passwordRequired) {
            passwordResetEmail = email.trim().toLowerCase();
            document.getElementById("studentPasswordError").textContent = "";
            passwordResetRequestStatus.textContent = "";
            studentPassword.value = "";
            setLoginView("studentPassword");
            return;
        }
        showVerificationDialog();
    }).catch(error => {
        userLoginStatus.textContent = error.message;
        userLoginSubmit.disabled = false;
    });
});

verifyResend.addEventListener("click", async () => {
    if (verifyResend.disabled) return;
    verifyResend.disabled = true;
    verifyResend.textContent = "Sending a new code...";
    try {
        const response = await fetch("/api/v1/auth/resend", {
            method: "POST",
            credentials: "same-origin"
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) {
            if (response.status === 410) {
                stopResendCountdown();
                verifyDialog.close();
                setLoginView("user");
                userLoginStatus.textContent = body?.error?.message || "This verification attempt expired. Start a new sign-in.";
                loginDialog.showModal();
                return;
            }
            throw new Error(body?.error?.message || "A new code could not be sent.");
        }
        configureVerificationAttempt(body, verificationEmail);
        verifyCode.value = "";
        document.getElementById("verifyCodeError").textContent = "";
        verifyResendStatus.textContent = "Code has been sent, valid for 60s";
        verifyCode.focus();
    } catch (error) {
        startResendCountdown();
        verifyResendStatus.textContent = error.message;
    }
});

document.getElementById("closeVerifyDialog").addEventListener("click", () => verifyDialog.close());
// LOG7: Verify student codes and complete first-time password setup.
verifyForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const code = verifyCode.value.trim();
    const errorElement = document.getElementById("verifyCodeError");
    const statusElement = document.getElementById("verifyStatus");
    errorElement.textContent = "";
    statusElement.textContent = "";
    if (!new RegExp(`^\\d{${verificationCodeLength}}$`).test(code)) {
        errorElement.textContent = `Enter the ${verificationCodeLength}-digit verification code.`;
        verifyCode.reportValidity();
        return;
    }
    const submitButton = verifyForm.querySelector(".login-submit");
    submitButton.disabled = true;
    try {
        const response = await fetch("/api/v1/verify", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            credentials: "same-origin",
            body: JSON.stringify({ code })
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) {
            if (response.status === 410) {
                submitButton.disabled = false;
                verifyCode.value = "";
                stopResendCountdown();
                verifyDialog.close();
                setLoginView("user");
                const emailValid = validateSchoolEmail(userEmail, document.getElementById("userEmailError"));
                updateUserLoginAvailability(emailValid);
                document.getElementById("userLoginStatus").textContent = body?.error?.message || "This verification attempt expired. Start a new sign-in.";
                loginDialog.showModal();
                return;
            }
            throw new Error(body?.error?.message || "Verification failed.");
        }
        if (body.newAccountCreated === true) {
            try {
                sessionStorage.setItem(
                    "pals:new-account-onboarding-email",
                    String(body.account?.email || userEmail.value).trim().toLowerCase()
                );
            } catch (error) {
                console.error("Unable to stage the one-time new-account onboarding handoff:", error);
            }
        }
        stopResendCountdown();
        verifyDialog.close();
        if (body.passwordSetupRequired) {
            passwordSetupForm.reset();
            document.getElementById("passwordSetupError").textContent = "";
            document.getElementById("passwordSetupDescription").textContent =
                "Create a password to secure your PALs account. You must set it before continuing.";
            passwordSetupDialog.showModal();
            document.getElementById("newStudentPassword").focus();
            return;
        }
        window.location.assign("/pals");
    } catch (error) {
        statusElement.textContent = error.message;
        submitButton.disabled = false;
    }
});

passwordSetupDialog.addEventListener("cancel", event => {
    event.preventDefault();
    document.getElementById("newStudentPassword").focus();
});

passwordSetupForm.addEventListener("submit", async event => {
    event.preventDefault();
    const password = document.getElementById("newStudentPassword").value;
    const confirmation = document.getElementById("confirmStudentPassword").value;
    const errorElement = document.getElementById("passwordSetupError");
    errorElement.textContent = "";
    if (password !== confirmation) {
        errorElement.textContent = "The passwords do not match.";
        return;
    }
    if (password.length < 8 || !/[a-z]/.test(password) || !/[A-Z]/.test(password)
        || !/[0-9]/.test(password) || !/[\p{P}\p{S}]/u.test(password)) {
        errorElement.textContent = "Use at least 8 characters with uppercase, lowercase, a number, and a symbol.";
        return;
    }

    const submitButton = passwordSetupForm.querySelector(".login-submit");
    submitButton.disabled = true;
    try {
        const response = await fetch("/api/v1/auth/password", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            credentials: "same-origin",
            body: JSON.stringify({ password })
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(body?.error?.message || "The password could not be saved.");
        passwordSetupDialog.close();
        window.location.assign("/pals");
    } catch (error) {
        errorElement.textContent = error.message;
        submitButton.disabled = false;
    }
});

// LOG8: Authenticate returning students with an existing password.
studentPasswordLoginForm.addEventListener("submit", async event => {
    event.preventDefault();
    const email = studentPasswordEmail.value.trim();
    const validEmail = validateSchoolEmail(studentPasswordEmail, document.getElementById("studentPasswordEmailError"));
    const errorElement = document.getElementById("studentPasswordError");
    errorElement.textContent = "";
    if (!validEmail || !studentPassword.value) {
        if (!studentPassword.value) studentPassword.reportValidity();
        return;
    }

    studentPasswordSubmit.disabled = true;
    try {
        const response = await fetch("/api/v1/auth/password/login", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            credentials: "same-origin",
            body: JSON.stringify({ email, password: studentPassword.value, termsAccepted: acceptTerms.checked })
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(body?.error?.message || "The school email or password is incorrect.");
        userEmail.value = email;
        configureVerificationAttempt(body, email);
        studentPassword.value = "";
        showVerificationDialog();
    } catch (error) {
        errorElement.textContent = error.message;
        studentPasswordSubmit.disabled = false;
        studentPassword.value = "";
        studentPassword.focus();
    }
});

forgotStudentPassword.addEventListener("click", async event => {
    event.preventDefault();
    passwordResetRequestStatus.textContent = "";
    if (!passwordResetEmail) {
        passwordResetRequestStatus.textContent = "Start sign-in with your school email first.";
        return;
    }

    forgotStudentPassword.setAttribute("aria-disabled", "true");
    try {
        const response = await fetch("/api/v1/auth/password/reset", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            credentials: "same-origin",
            body: JSON.stringify({ email: passwordResetEmail })
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok)
            throw new Error(body?.error?.message || "A password change email could not be requested.");

        passwordResetSentDialog.querySelector("[data-password-reset-email]").textContent = passwordResetEmail;
        passwordResetSentDialog.showModal();
    } catch (error) {
        passwordResetRequestStatus.textContent = error.message;
    } finally {
        forgotStudentPassword.removeAttribute("aria-disabled");
    }
});

passwordResetSentDialog.querySelectorAll("[data-password-reset-close]").forEach(button => {
    button.addEventListener("click", () => passwordResetSentDialog.close());
});

// LOG9: Authenticate administrators/developers with password and TOTP.
adminLoginForm.addEventListener("submit", async (event) => {
    event.preventDefault();
    const adminLoginStatus = document.getElementById("adminLoginStatus");
    const adminAddress = adminEmail.value.trim().toLowerCase();
    if (!validateAdminEmail(adminEmail, document.getElementById("adminEmailError"))) {
        adminEmail.reportValidity();
        return;
    }
    if (adminCredentialStage === "email") {
        adminMfaCode.value = "";
        adminPassword.value = "";
        setAdminCredentialStage("password");
        adminLoginStatus.textContent = "";
        return;
    }

    const submitButton = adminCredentialSubmit;
    submitButton.disabled = true;
    adminLoginStatus.textContent = adminCredentialStage === "totp"
        ? "Verifying authenticator code…"
        : "Signing in…";
    try {
        const response = await fetch(
            adminCredentialStage === "totp" ? "/admin/dev/mfa/verify" : "/admin/dev/login",
            {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                credentials: "same-origin",
                body: JSON.stringify(adminCredentialStage === "totp"
                    ? { code: adminMfaCode.value }
                    : { email: adminAddress, password: adminPassword.value })
            }
        );
        const body = await response.json().catch(() => ({}));
        if (!response.ok) {
            adminLoginStatus.textContent = response.status === 429
                ? "Too many sign-in attempts. Wait a few minutes before trying again."
                : body?.error?.message || "Administrator sign-in failed.";
            if (adminCredentialStage === "totp") {
                adminMfaCode.value = "";
                adminMfaCode.focus();
            } else {
                submitButton.disabled = false;
                adminPassword.focus();
            }
            return;
        }
        if (body.data?.status === "mfa_required") {
            setAdminCredentialStage("totp");
            adminLoginStatus.textContent = "Enter the current time-based one-time password from your authenticator app.";
            return;
        }
        if (body.data?.status === "mfa_setup_required") {
            window.location.assign("/admin/");
            return;
        }
        if (body.data?.status !== "authenticated") {
            throw new Error("The authentication service returned an unexpected sign-in status.");
        }
        sessionStorage.setItem("pals.developer.email", body.data.email);
        window.location.assign("/admin/pals.html");
    } catch (error) {
        adminLoginStatus.textContent = error.message;
        submitButton.disabled = false;
    } finally {
        adminPassword.value = "";
        updateAdminSubmitState();
    }
});

// LOG10: Handle dialog dismissal and surface initialization failures.
loginDialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    loginDialog.close();
});
loginDialog.addEventListener("click", (event) => {
    if (event.target === loginDialog) {
        loginDialog.close();
    }
});

}

initializeLogin().catch(error => {
    const status = document.getElementById("loginComponent");
    if (status) status.textContent = error.message;
});
