using System.Text.Encodings.Web;
using System.Text.Json;
using CampusConnect.Models;
using CampusConnect.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CampusConnect.Controllers
{
    [Authorize]
    [Route("/Admin/[controller]/{action=Index}")]
    public class UsersController : Controller
    {
        private static readonly JsonSerializerOptions SafeJsonOptions = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.Default
        };

        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<IdentityRole> _roleManager;
        private readonly TripListService _tripListService;
        private readonly int _pageSize = 25;

        public UsersController(
            UserManager<ApplicationUser> userManager,
            RoleManager<IdentityRole> roleManager,
            TripListService tripListService)
        {
            _userManager = userManager;
            _roleManager = roleManager;
            _tripListService = tripListService;
        }

        [Authorize(Roles = "admin")]
        public async Task<IActionResult> Index(string? id, int? pageIndex, string? search, string? rota, string? cidade, string? instituicao)
        {
            IQueryable<ApplicationUser> query = _userManager.Users;

            if (search != null)
            {
                query = query.Where(p => p.Nome.Contains(search) || p.Sobrenome.Contains(search));
            }

            if (rota != null && rota.Length > 0)
            {
                query = query.Where(p => p.Rota.Contains(rota));
            }

            if (cidade != null && cidade.Length > 0)
            {
                query = query.Where(p => p.Cidade.Contains(cidade));
            }

            if (instituicao != null && instituicao.Length > 0)
            {
                query = query.Where(p => p.Instituicao.Contains(instituicao));
            }

            if (pageIndex == null || pageIndex < 1)
            {
                pageIndex = 1;
            }

            decimal count = query.Count();
            int totalPages = (int)Math.Ceiling(count / _pageSize);
            query = query.Skip(((int)pageIndex - 1) * _pageSize).Take(_pageSize);

            var users = query.ToList();

            ViewBag.Users = users;

            ViewBag.PageIndex = pageIndex;
            ViewBag.TotalPages = totalPages;
            ViewBag.Search = string.IsNullOrEmpty(search) ? "" : search;

            var SearchUsers = new SearchUsers()
            {
                Search = search,
                Rota = rota,
                Cidade = cidade,
                Instituicao = instituicao,
            };

            var todasInstituicoes = _userManager.Users.Select(u => u.Instituicao).Distinct().ToList();
            var todasAsRotas = _userManager.Users.Select(u => u.Rota).Distinct().ToList();
            var todasAsCidades = _userManager.Users.Select(u => u.Cidade).Distinct().ToList();

            ViewData["Instituicoes"] = todasInstituicoes;
            ViewData["Rotas"] = todasAsRotas;
            ViewData["Cidades"] = todasAsCidades;

            var allRoles = _roleManager.Roles
                .Select(r => new SelectListItem
                {
                    Value = r.Name,
                    Text = r.Name
                })
                .Distinct()
                .ToList();
            ViewBag.AllRoles = allRoles;

            var userRoles = new Dictionary<string, string>();
            foreach (var user in users)
            {
                var roles = await _userManager.GetRolesAsync(user);
                userRoles[user.Id] = roles.FirstOrDefault() ?? "Nenhuma classe atribuída";
            }
            ViewBag.UserRoles = userRoles;
            var availableRoles = _roleManager.Roles.ToList();

            var items = new List<SelectListItem>();
            foreach (var role in availableRoles)
            {
                items.Add(new SelectListItem { Text = role.NormalizedName, Value = role.Name });
            }

            ViewBag.SelectItems = items;

            return View(SearchUsers);
        }

        [HttpPost]
        [Authorize(Roles = "admin")]
        public async Task<IActionResult> EditRole(string? id, string? newRole)
        {
            if (id == null || newRole == null)
            {
                return RedirectToAction("Index", "Users");
            }

            var appUser = await _userManager.FindByIdAsync(id);
            if (appUser == null)
            {
                return RedirectToAction("Index", "Users");
            }

            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser is null)
            {
                return Challenge();
            }
            if (currentUser.Id == appUser.Id)
            {
                TempData["ErrorMessage"] = "Você não pode alterar seu próprio nível de acesso.";
                return RedirectToAction("Index", "Users");
            }

            var roleExists = await _roleManager.RoleExistsAsync(newRole);
            if (!roleExists)
            {
                return RedirectToAction("Index", "Users", new { id });
            }

            var userRoles = await _userManager.GetRolesAsync(appUser);
            if (userRoles.Contains("admin") && !string.Equals(newRole, "admin", StringComparison.OrdinalIgnoreCase))
            {
                var admins = await _userManager.GetUsersInRoleAsync("admin");
                if (admins.Count <= 1)
                {
                    TempData["ErrorMessage"] = "Não é possível remover ou rebaixar o único administrador ativo.";
                    return RedirectToAction("Index", "Users", new { id });
                }
            }

            await _userManager.RemoveFromRolesAsync(appUser, userRoles);
            var result = await _userManager.AddToRoleAsync(appUser, newRole);

            if (result.Succeeded)
            {
                await _userManager.UpdateSecurityStampAsync(appUser);
                TempData["SuccessMessage"] = "Permissão atualizada com sucesso.";
            }
            else
            {
                TempData["ErrorMessage"] = "Ocorreu um erro ao alterar a permissão.";
            }

            return RedirectToAction("Index", "Users", new { id });
        }

        [HttpGet]
        [Authorize(Roles = "admin,motorista")]
        public async Task<IActionResult> Call(string? date, string? rota, string? cidade, string? instituicao, CancellationToken ct)
        {
            var (_, _, today, _) = _tripListService.GetClock();
            var targetDate = today;
            if (!string.IsNullOrWhiteSpace(date) && TripListService.TryParseDate(date, out var parsed))
            {
                targetDate = parsed;
            }

            var callData = await _tripListService.GetCallDataAsync(targetDate, instituicao, cidade, rota, ct);
            var (instituicoes, cidades, rotas) = await _tripListService.GetFilterOptionsAsync(ct);

            var vm = new CallPageViewModel
            {
                SelectedDate = callData.Date,
                Instituicao = instituicao?.Trim(),
                Cidade = cidade?.Trim(),
                Rota = rota?.Trim(),
                InstituicoesDisponiveis = instituicoes,
                CidadesDisponiveis = cidades,
                RotasDisponiveis = rotas,
                InitialStateJson = JsonSerializer.Serialize(callData, SafeJsonOptions)
            };

            return View(vm);
        }

        [HttpGet]
        [Authorize(Roles = "admin,motorista")]
        public async Task<IActionResult> CallData(string? date, string? instituicao, string? cidade, string? rota, CancellationToken ct)
        {
            var targetDate = _tripListService.GetClock().Today;
            if (!string.IsNullOrWhiteSpace(date) && !TripListService.TryParseDate(date, out targetDate))
            {
                return BadRequest(new ApiErrorResponse
                {
                    Code = "invalid_date",
                    Message = "Data inválida."
                });
            }

            var callData = await _tripListService.GetCallDataAsync(targetDate, instituicao, cidade, rota, ct);
            return Ok(callData);
        }

        [HttpPost]
        [Authorize(Roles = "admin,motorista")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleCheck([FromBody] ToggleCheckRequest? request, CancellationToken ct)
        {
            if (request is null)
            {
                return BadRequest(new ApiErrorResponse
                {
                    Code = "invalid_request",
                    Message = "Requisição inválida."
                });
            }

            var (status, success, error) = await _tripListService.ToggleCheckAsync(request, ct);
            return status == 200 ? Ok(success) : StatusCode(status, error);
        }

        [HttpPost]
        [Authorize(Roles = "admin,motorista")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetTripVehicle([FromBody] SetTripVehicleRequest? request, CancellationToken ct)
        {
            var adminUserId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(adminUserId))
            {
                return Unauthorized();
            }

            if (request is null)
            {
                return BadRequest(new ApiErrorResponse
                {
                    Code = "invalid_request",
                    Message = "Requisição inválida."
                });
            }

            var (status, success, error) = await _tripListService.SetTripVehicleAsync(adminUserId, request, ct);
            return status == 200 ? Ok(success) : StatusCode(status, error);
        }

        [Authorize(Roles = "admin")]
        public IActionResult FullReport(string? rota, string? cidade, string? instituicao)
        {
            IQueryable<ApplicationUser> query = _userManager.Users;

            if (rota != null && rota.Length > 0)
            {
                query = query.Where(p => p.Rota.Contains(rota));
            }

            if (cidade != null && cidade.Length > 0)
            {
                query = query.Where(p => p.Cidade.Contains(cidade));
            }

            if (instituicao != null && instituicao.Length > 0)
            {
                query = query.Where(p => p.Instituicao.Contains(instituicao));
            }

            var users = query.ToList();

            ViewBag.Users = users;

            var SearchUsers = new SearchUsers()
            {
                Rota = rota,
                Cidade = cidade,
                Instituicao = instituicao,
            };

            var todasInstituicoes = _userManager.Users.Select(u => u.Instituicao).Distinct().ToList();
            var todasAsRotas = _userManager.Users.Select(u => u.Rota).Distinct().ToList();
            var todasAsCidades = _userManager.Users.Select(u => u.Cidade).Distinct().ToList();

            ViewData["Instituicoes"] = todasInstituicoes;
            ViewData["Rotas"] = todasAsRotas;
            ViewData["Cidades"] = todasAsCidades;

            return View(SearchUsers);
        }

        [HttpPost]
        [Authorize(Roles = "admin")]
        public async Task<IActionResult> DeleteAccount(string? id)
        {
            if (id == null)
            {
                return RedirectToAction("Index", "Users");
            }

            var appUser = await _userManager.FindByIdAsync(id);

            if (appUser == null)
            {
                return RedirectToAction("Index", "Users");
            }

            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser is null)
            {
                return Challenge();
            }
            if (currentUser.Id == appUser.Id)
            {
                TempData["ErrorMessage"] = "Você não pode excluir sua própria conta.";
                return RedirectToAction("Index", "Users", new { id });
            }

            if (await _userManager.IsInRoleAsync(appUser, "admin"))
            {
                var admins = await _userManager.GetUsersInRoleAsync("admin");
                if (admins.Count <= 1)
                {
                    TempData["ErrorMessage"] = "Não é possível remover ou rebaixar o único administrador ativo.";
                    return RedirectToAction("Index", "Users", new { id });
                }
            }

            var result = await _userManager.DeleteAsync(appUser);
            if (result.Succeeded)
            {
                return RedirectToAction("Index", "Users");
            }

            return RedirectToAction("Index", "Users", new { id });
        }
    }
}
