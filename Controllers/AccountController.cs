using CampusConnect.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace CampusConnect.Controllers
{
    public class AccountController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly TransportSettings _transportSettings;

        public AccountController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            IOptions<TransportSettings> transportSettings)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _transportSettings = transportSettings.Value;
        }

        public IActionResult Register()
        {
            if (_signInManager.IsSignedIn(User))
            {
                return RedirectToAction("Index", "Home");
            }
            return View();
        }

        [HttpPost]
        [EnableRateLimiting("auth-register")]
        public async Task<IActionResult> Register(RegisterDto registerDto)
        {
            if (_signInManager.IsSignedIn(User))
            {
                return RedirectToAction("Index", "Home");
            }

            ValidateLocationAndInstitution(
                registerDto.Cidade,
                registerDto.Rota,
                registerDto.Instituicao,
                registerDto.NovaInstituicao,
                out var resolvedInstitution);

            if (!ModelState.IsValid)
            {
                return View(registerDto);
            }

            var email = registerDto.Email.Trim();
            var user = new ApplicationUser
            {
                Nome = registerDto.Nome.Trim(),
                Sobrenome = registerDto.Sobrenome.Trim(),
                UserName = email,
                Email = email,
                PhoneNumber = registerDto.Telefone.Trim(),
                Cidade = registerDto.Cidade.Trim().ToUpperInvariant(),
                Rota = registerDto.Rota.Trim(),
                Instituicao = resolvedInstitution,
                Curso = registerDto.Curso.Trim(),
                Matricula = registerDto.Matricula.Trim(),
                Periodo = registerDto.Periodo.Trim()
            };

            var result = await _userManager.CreateAsync(user, registerDto.Senha);

            if (result.Succeeded)
            {
                await _userManager.AddToRoleAsync(user, "aluno");
                await _signInManager.SignInAsync(user, false);

                return RedirectToAction("Index", "Home");
            }

            var hasDuplicate = result.Errors.Any(e =>
                string.Equals(e.Code, "DuplicateUserName", StringComparison.Ordinal) ||
                string.Equals(e.Code, "DuplicateEmail", StringComparison.Ordinal));

            if (hasDuplicate)
            {
                ModelState.AddModelError(
                    string.Empty,
                    "Não foi possível concluir o cadastro com os dados informados. Verifique o e-mail ou tente entrar na sua conta.");
            }

            foreach (var error in result.Errors)
            {
                if (string.Equals(error.Code, "DuplicateUserName", StringComparison.Ordinal) ||
                    string.Equals(error.Code, "DuplicateEmail", StringComparison.Ordinal))
                {
                    continue;
                }

                ModelState.AddModelError(string.Empty, TranslateIdentityPasswordError(error));
            }

            return View(registerDto);
        }

        public IActionResult Login()
        {
            if (_signInManager.IsSignedIn(User))
            {
                return RedirectAfterAuthenticatedPrincipal();
            }

            return View();
        }

        [HttpPost]
        [EnableRateLimiting("auth-login")]
        public async Task<IActionResult> Login(LoginDto loginDto)
        {
            if (_signInManager.IsSignedIn(User))
            {
                return RedirectAfterAuthenticatedPrincipal();
            }
            if (!ModelState.IsValid)
            {
                return View(loginDto);
            }

            var email = loginDto.Email.Trim();
            var result = await _signInManager.PasswordSignInAsync(
                email,
                loginDto.Senha,
                loginDto.LembrarDeMim,
                lockoutOnFailure: true);

            if (result.Succeeded)
            {
                var signedUser = await _userManager.FindByEmailAsync(email);
                if (signedUser != null
                    && await _userManager.IsInRoleAsync(signedUser, "motorista")
                    && !await _userManager.IsInRoleAsync(signedUser, "admin"))
                {
                    return Redirect("/Motorista/Rotas");
                }

                return RedirectToAction("Index", "Home");
            }

            if (result.IsLockedOut)
            {
                ViewBag.ErrorMessage = "Conta temporariamente bloqueada por excesso de tentativas. Aguarde 15 minutos e tente novamente.";
            }
            else
            {
                ViewBag.ErrorMessage = "Tentativa de login inválida.";
            }

            return View(loginDto);
        }

        [HttpPost]
        public async Task<IActionResult> Logout()
        {
            if (_signInManager.IsSignedIn(User))
            {
                await _signInManager.SignOutAsync();
            }

            return RedirectToAction("Index", "Home");
        }

        [Authorize]
        public async Task<IActionResult> Profile()
        {
            var appUser = await _userManager.GetUserAsync(User);
            if (appUser == null)
            {
                return RedirectToAction("Index", "Home");
            }

            var profileDto = new ProfileDto
            {
                Nome = appUser.Nome,
                Sobrenome = appUser.Sobrenome,
                Email = appUser.Email ?? "",
                Telefone = appUser.PhoneNumber ?? "",
                Cidade = appUser.Cidade,
                Rota = appUser.Rota,
                Instituicao = appUser.Instituicao.ToUpperInvariant(),
                Curso = appUser.Curso,
                Matricula = appUser.Matricula,
                Periodo = appUser.Periodo
            };

            return View(profileDto);
        }

        [Authorize]
        [HttpPost]
        public async Task<IActionResult> Profile(ProfileDto profileDto)
        {
            ValidateLocationAndInstitution(
                profileDto.Cidade,
                profileDto.Rota,
                profileDto.Instituicao,
                profileDto.NovaInstituicao,
                out var resolvedInstitution);

            if (!ModelState.IsValid)
            {
                ViewBag.ErrorMessage = "Verifique os campos informados.";
                return View(profileDto);
            }

            var appUser = await _userManager.GetUserAsync(User);
            if (appUser == null)
            {
                return RedirectToAction("Index", "Home");
            }

            var newEmail = profileDto.Email.Trim();
            var emailChanged = !string.Equals(appUser.Email, newEmail, StringComparison.OrdinalIgnoreCase);
            if (emailChanged)
            {
                var currentPasswordOk = !string.IsNullOrWhiteSpace(profileDto.SenhaAtual) &&
                                        await _userManager.CheckPasswordAsync(appUser, profileDto.SenhaAtual);
                if (!currentPasswordOk)
                {
                    TempData["ErrorMessage"] = "Para alterar o e-mail, informe sua senha atual corretamente.";
                    return RedirectToAction("Profile");
                }
            }

            appUser.Nome = profileDto.Nome.Trim();
            appUser.Sobrenome = profileDto.Sobrenome.Trim();
            appUser.UserName = newEmail;
            appUser.Email = newEmail;
            appUser.PhoneNumber = profileDto.Telefone.Trim();
            appUser.Cidade = profileDto.Cidade.Trim().ToUpperInvariant();
            appUser.Instituicao = resolvedInstitution;
            appUser.Rota = profileDto.Rota.Trim();
            appUser.Curso = profileDto.Curso.Trim();
            appUser.Matricula = profileDto.Matricula.Trim();
            appUser.Periodo = profileDto.Periodo.Trim();

            var result = await _userManager.UpdateAsync(appUser);

            if (result.Succeeded)
            {
                TempData["SuccessMessage"] = "Perfil atualizado com sucesso";
            }
            else
            {
                TempData["ErrorMessage"] = "Não foi possível atualizar o perfil: " + result.Errors.First().Description;
            }

            return RedirectToAction("Profile");
        }

        [Authorize]
        public IActionResult Password()
        {
            return View();
        }

        [Authorize]
        [HttpPost]
        [EnableRateLimiting("auth-password")]
        public async Task<IActionResult> Password(PasswordDto passwordDto)
        {
            if (!ModelState.IsValid)
            {
                return View();
            }

            var appUser = await _userManager.GetUserAsync(User);
            if (appUser == null)
            {
                return RedirectToAction("Index", "Home");
            }

            var result = await _userManager.ChangePasswordAsync(
                appUser,
                passwordDto.SenhaAtual,
                passwordDto.NovaSenha);

            if (result.Succeeded)
            {
                ViewBag.SuccessMessage = "Senha atualizada com sucesso";
            }
            else
            {
                ViewBag.ErrorMessage = "Não foi possível atualizar a senha: " +
                    TranslateIdentityPasswordError(result.Errors.First());
            }

            return View();
        }

        public IActionResult AccessDenied()
        {
            return RedirectToAction("Index", "Home");
        }

        public IActionResult ForgotPassword()
        {
            if (_signInManager.IsSignedIn(User))
            {
                return RedirectToAction("Index", "Home");
            }

            return View();
        }

        private void ValidateLocationAndInstitution(
            string? cidade,
            string? rota,
            string? instituicao,
            string? novaInstituicao,
            out string resolvedInstitution)
        {
            resolvedInstitution = string.Empty;

            if (!CampusOptions.IsValidCidade(cidade))
            {
                ModelState.AddModelError(nameof(RegisterDto.Cidade), "Selecione uma cidade válida.");
            }

            if (!CampusOptions.IsValidRota(rota, _transportSettings))
            {
                ModelState.AddModelError(nameof(RegisterDto.Rota), "Selecione uma rota válida.");
            }

            if (!CampusOptions.IsValidInstituicao(instituicao))
            {
                ModelState.AddModelError(nameof(RegisterDto.Instituicao), "Selecione uma instituição válida.");
                return;
            }

            if (string.Equals(instituicao!.Trim(), "OUTRA", StringComparison.OrdinalIgnoreCase))
            {
                var custom = novaInstituicao?.Trim() ?? string.Empty;
                if (custom.Length is < 1 or > 100)
                {
                    ModelState.AddModelError(nameof(RegisterDto.NovaInstituicao), "Informe o nome da sua instituição (1 a 100 caracteres).");
                    return;
                }
                resolvedInstitution = custom.ToUpperInvariant();
                return;
            }

            resolvedInstitution = instituicao.Trim().ToUpperInvariant();
        }

        private IActionResult RedirectAfterAuthenticatedPrincipal()
        {
            if (User.IsInRole("motorista") && !User.IsInRole("admin"))
            {
                return Redirect("/Motorista/Rotas");
            }

            return RedirectToAction("Index", "Home");
        }

        private static string TranslateIdentityPasswordError(IdentityError error) => error.Code switch
        {
            "PasswordTooShort" => "A senha deve ter pelo menos 8 caracteres.",
            "PasswordRequiresDigit" => "A senha deve conter pelo menos um número.",
            "PasswordRequiresLowercase" => "A senha deve conter pelo menos uma letra minúscula.",
            "PasswordRequiresUniqueChars" => "A senha deve conter pelo menos 4 caracteres diferentes.",
            "PasswordMismatch" => "A senha atual está incorreta.",
            _ => error.Description
        };
    }
}
