using System.Windows;
using System.Windows.Controls;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.App.Views;

public partial class DynamicParameterPanel : UserControl
{
    public DynamicParameterPanel()
    {
        InitializeComponent();
    }
}

public sealed class ParameterTemplateSelector : DataTemplateSelector
{
    public DataTemplate? NumericTemplate { get; set; }

    public DataTemplate? EnumTemplate { get; set; }

    public DataTemplate? BooleanTemplate { get; set; }

    public DataTemplate? TextTemplate { get; set; }

    public DataTemplate? ReadOnlyTemplate { get; set; }

    public DataTemplate? CurveTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not ParameterItemViewModel param)
        {
            return base.SelectTemplate(item, container);
        }

        return param.Kind switch
        {
            ParameterKind.Curve => CurveTemplate,
            ParameterKind.ReadOnly => ReadOnlyTemplate,
            _ when param.IsReadOnly => ReadOnlyTemplate ?? TextTemplate,
            ParameterKind.Numeric => NumericTemplate,
            ParameterKind.Enum => EnumTemplate,
            ParameterKind.Boolean => BooleanTemplate,
            ParameterKind.Text => TextTemplate,
            _ => TextTemplate
        };
    }
}
