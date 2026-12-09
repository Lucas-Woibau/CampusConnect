using CampusConnect.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace CampusConnect.Services
{
    public class DatabaseInitializer
    {
        public static async Task SeedDataAscync(
            UserManager<ApplicationUser>? userManager,
            RoleManager<IdentityRole>? roleManager,
            IConfiguration? configuration = null)
        {
            if (userManager == null || roleManager == null)
            {
                return;
            }

            foreach (var roleName in new[] { "admin", "aluno", "motorista" })
            {
                if (!await roleManager.RoleExistsAsync(roleName))
                {
                    await roleManager.CreateAsync(new IdentityRole(roleName));
                }
            }

            if (configuration == null)
            {
                return;
            }

            var seedEmail = configuration["SeedAdmin:Email"]?.Trim();
            var seedPassword = configuration["SeedAdmin:Password"];
            if (string.IsNullOrWhiteSpace(seedEmail) || string.IsNullOrWhiteSpace(seedPassword))
            {
                return;
            }

            var existingAdmins = await userManager.GetUsersInRoleAsync("admin");
            if (existingAdmins.Count > 0)
            {
                return;
            }

            var existingUser = await userManager.FindByEmailAsync(seedEmail);
            if (existingUser != null)
            {
                await userManager.AddToRoleAsync(existingUser, "admin");
                return;
            }

            var user = new ApplicationUser
            {
                Nome = "Administrador",
                Sobrenome = "CampusConnect",
                UserName = seedEmail,
                Email = seedEmail
            };

            var result = await userManager.CreateAsync(user, seedPassword);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(user, "admin");
            }
        }
    }
}
